using System.Collections.Generic;
using System.Reflection;
using DV.Utils;
using UnityEngine;
using DV;
using DV.CabControls;
using DV.Damage;
using DV.Simulation.Brake;
using DV.Simulation.Cars;
using DV.VFX;
using DV.Wheels;

namespace PhysxSimulationRework
{
	/// <summary>
	/// Sichtbare und hörbare Folgen von Schäden an Güterwagen in Spielernähe:
	/// • Flachstellen-Geräusch (wie bisher, zentral verwaltet)
	/// • NEU: Defekt-Wackeln: Wippen, Kippen und Schwingen um drei Achsen durch die Wagenmitte,
	///   Stärke linear über den Schaden – der ganze Wagenkasten samt Anbauteilen, ohne Drehgestelle
	///
	/// Rein lokal und visuell: bewegt werden nur Teile unterhalb des Wagens, nie der Rigidbody
	/// oder die Kollisions-Objekte → keine Auswirkung auf Physik, Entgleisung oder Multiplayer-Synchronität.
	/// Die Eingaben (Tempo, Schaden, Wagen-GUID) sind bei allen Spielern gleich.
	/// </summary>
	internal static class DamageEffects
	{
		private const float CHECK_INTERVAL = 0.2f;
		private const float MAX_DISTANCE = 150f;
		private const float MAX_DISTANCE_SQR = MAX_DISTANCE * MAX_DISTANCE;

		// GEÄNDERT: 24 Wagen × 2 Quellen überstiegen Unitys 32 echte Stimmen
		private const int MAX_ACTIVE_CARS = 8;

		private const float SOURCE_RELEASE_DELAY = 10f;
		private const float WHEEL_RADIUS = 0.7f;
		private const float MIN_SOUND_DAMAGE = 0.10f;
		private const float MIN_SPEED_KMH = 2.5f;
		private const float MAX_WHEEL_SLIDE = 0.01f;

		private const float WOBBLE_FULL_SPEED = 100f;
		private const float WOBBLE_MIN_SPEED = 5f;
		private const float FLOOR_ABOVE_BOGIE = 0.8f;

		private sealed class WobbleTarget
		{
			public Transform t = null!;

			// Grundstellung lokal zum Elternobjekt
			public Vector3 basePos;
			public Quaternion baseRot;

			// zuletzt von uns gesetzte Stellung – weicht die aktuelle davon ab, hat das Spiel
			// das Teil selbst bewegt (Puffer einfedern, Kette/Spindel animieren) → neue Grundstellung
			public bool hasApplied;
			public Vector3 appliedPos;
			public Quaternion appliedRot;

			// am Frame-Ende auf die Grundstellung zurückgesetzt (siehe EndOfFrame)
			public bool restored;

			// Stellvertreter: Das echte Teil trägt einen Collider am Wagen-Rigidbody und darf nicht bewegt
			// werden (z. B. Kohlehaufen im Tender). Stattdessen wackelt eine reine Optik-Kopie, das Original
			// wird so lange nur unsichtbar gerendert (forceRenderingOff) und behält Collider und Logik.
			public Transform? source;
			public MeshRenderer? sourceRenderer;
			public MeshFilter? sourceFilter;
			public MeshRenderer? proxyRenderer;
			public MeshFilter? proxyFilter;
		}

		private sealed class Entry
		{
			public TrainCar car = null!;
			public float distanceSqr;
			public float lastRequiredTime;

			// Audio
			public AudioSource? front;
			public AudioSource? rear;

			// Wackeln
			public List<WobbleTarget>? targets;
			public bool targetsResolved;
			public Vector3 center;      // Mitte zwischen den Drehgestellen (Wagen-Koordinaten)
			public float halfLength;    // halbe Wagenlänge (Mitte bis Kupplung)
			public float nextExternalScan;
			public readonly HashSet<Transform> externalRoots = new HashSet<Transform>();
			public float seed;
			public float phasePitch;
			public float phaseRoll;
			public float phaseYaw;
			public float amplitude;     // geglättet
			public float targetAmplitude;
			public bool wobbleApplied;
			public readonly List<GameObject> proxies = new List<GameObject>();
		}

		private static readonly Dictionary<TrainCar, Entry> entries = new Dictionary<TrainCar, Entry>();
		private static readonly List<Entry> candidates = new List<Entry>();
		private static readonly List<Entry> wobbling = new List<Entry>();
		private static readonly List<TrainCar> tmpRemove = new List<TrainCar>();
		private static readonly HashSet<string> reportedNoRoots = new HashSet<string>();

		private static AudioClip? damagedSlow;
		private static float nextClipSearch;

		private static float nextCheck;

		// -------------------------------------------------
		// Auswahl (Runner.Update, intern 5× pro Sekunde)
		// -------------------------------------------------
		internal static void Update()
		{
			if (Time.unscaledTime < nextCheck)
				return;

			nextCheck = Time.unscaledTime + CHECK_INTERVAL;

			var s = Main.Active;
			bool sound = s.enableFlatspotSound;
			bool wobble = s.enableDamageWobble;
			var player = PlayerManager.PlayerTransform;

			candidates.Clear();

			if ((sound || wobble) && player != null)
			{
				Vector3 playerPos = player.position;
				var cars = Cars.All;

				for (int i = 0; i < cars.Count; i++)
				{
					var car = cars[i];
					if (car.IsLoco || car.derailed || car.rb == null || car.CarDamage == null)
						continue;

					float dSqr = (car.transform.position - playerPos).sqrMagnitude;
					if (dSqr > MAX_DISTANCE_SQR)
						continue;

					float damage = car.CarDamage.DamagePercentage;
					float minDamage = Mathf.Min(sound ? MIN_SOUND_DAMAGE : 1f, wobble ? Mathf.Max(0.01f, s.wobbleStartDamage / 100f) : 1f);
					if (damage < minDamage)
						continue;

					if (Cars.SpeedKmh(car) < MIN_SPEED_KMH)
						continue;

					if (car.adhesionController != null && car.adhesionController.wheelSlide > MAX_WHEEL_SLIDE)
						continue;

					if (!entries.TryGetValue(car, out var e))
					{
						e = new Entry { car = car };
						entries[car] = e;
					}

					e.distanceSqr = dSqr;
					candidates.Add(e);
				}
			}

			candidates.Sort((a, b) => a.distanceSqr.CompareTo(b.distanceSqr));

			int activeCount = Mathf.Min(MAX_ACTIVE_CARS, candidates.Count);
			float now = Time.unscaledTime;

			wobbling.Clear();

			for (int i = 0; i < activeCount; i++)
			{
				var e = candidates[i];
				e.lastRequiredTime = now;

				float damage = e.car.CarDamage.DamagePercentage;

				if (sound && damage >= MIN_SOUND_DAMAGE) UpdateAudio(e, damage);
				else StopAudio(e);

				// Loks, Slugs und Tender wackeln nicht (nur Wagen)
				e.targetAmplitude = wobble && !NoWobble(e.car) ? WobbleAmplitude(e.car, damage, s) : 0f;
			}

			// alle übrigen: Ton aus, Wackeln ausklingen lassen, nach einer Weile aufräumen
			tmpRemove.Clear();

			foreach (var pair in entries)
			{
				var e = pair.Value;

				if (pair.Key == null)
				{
					tmpRemove.Add(pair.Key!);
					continue;
				}

				if (now - e.lastRequiredTime > CHECK_INTERVAL * 1.5f)
				{
					StopAudio(e);
					e.targetAmplitude = 0f;

					if (now - e.lastRequiredTime > SOURCE_RELEASE_DELAY && !e.wobbleApplied)
					{
						DestroyAudio(e);
						tmpRemove.Add(pair.Key);
						continue;
					}
				}

				if (e.targetAmplitude > 0f || e.wobbleApplied)
					wobbling.Add(e);
			}

			for (int i = 0; i < tmpRemove.Count; i++)
			{
				if (entries.TryGetValue(tmpRemove[i], out var dead))
				{
					DestroyAudio(dead);
					DestroyProxies(dead);
				}

				entries.Remove(tmpRemove[i]);
			}
		}

		// -------------------------------------------------
		// Flachstellen-Geräusch
		// -------------------------------------------------
		private static void EnsureClip()
		{
			if (damagedSlow != null || Time.unscaledTime < nextClipSearch)
				return;

			nextClipSearch = Time.unscaledTime + 15f;

			foreach (var clip in Resources.FindObjectsOfTypeAll<AudioClip>())
			{
				if (clip != null && clip.name == "Wheels_DamagedSlow_01")
				{
					damagedSlow = clip;
					if (ModLog.WheelOn) ModLog.Wheel("Found Wheels_DamagedSlow_01");
					return;
				}
			}
		}

		private static void UpdateAudio(Entry e, float damage)
		{
			EnsureClip();
			if (damagedSlow == null || e.car.rb == null)
				return;

			EnsureSources(e);

			float rps = e.car.rb.velocity.magnitude / (2f * Mathf.PI * WHEEL_RADIUS);
			float wobblePitch = Mathf.Lerp(0.98f, 1.02f, Mathf.PerlinNoise(Time.time * 0.35f, 0f));
			float pitch = Mathf.Clamp(rps * 0.9f, 0.5f, 2.5f) * wobblePitch;

			// GEÄNDERT: AudioSource.volume ist auf 0..1 begrenzt
			float volume = Mathf.Clamp01(damage * 1.4f);

			Play(e.front, volume * 0.95f, pitch * 0.99f);
			Play(e.rear, volume, pitch * 1.01f);
		}

		private static void Play(AudioSource? src, float volume, float pitch)
		{
			if (src == null)
				return;

			src.volume = volume;
			src.pitch = pitch;

			if (!src.isPlaying)
				src.Play();
		}

		private static void EnsureSources(Entry e)
		{
			var car = e.car;

			if (e.front == null)
				e.front = CreateSource(car.FrontBogie != null ? car.FrontBogie.transform : car.transform);

			if (e.rear == null)
				e.rear = CreateSource(car.RearBogie != null ? car.RearBogie.transform : car.transform);
		}

		private static AudioSource CreateSource(Transform parent)
		{
			var src = parent.gameObject.AddComponent<AudioSource>();
			src.clip = damagedSlow;
			src.loop = true;
			src.playOnAwake = false;
			src.spatialBlend = 1f;
			src.spread = 25f;
			src.priority = 128;
			src.rolloffMode = AudioRolloffMode.Logarithmic;
			src.minDistance = 8f;
			src.maxDistance = 100f;
			src.dopplerLevel = 0.3f;

			var audioManager = SingletonBehaviour<AudioManager>.Instance;
			if (audioManager != null && audioManager.railWheelGroup != null)
				src.outputAudioMixerGroup = audioManager.railWheelGroup;

			return src;
		}

		private static void StopAudio(Entry e)
		{
			if (e.front != null && e.front.isPlaying) e.front.Stop();
			if (e.rear != null && e.rear.isPlaying) e.rear.Stop();
		}

		private static void DestroyAudio(Entry e)
		{
			if (e.front != null) UnityEngine.Object.Destroy(e.front);
			if (e.rear != null) UnityEngine.Object.Destroy(e.rear);
			e.front = null;
			e.rear = null;
		}

		// -------------------------------------------------
		// Wackeln (Wippen / Kippen / Schwingen)
		// -------------------------------------------------
		/// <summary>
		/// Stärke 0..1: linear über den Schaden (0 % Schaden = nichts, 100 % = voll),
		/// mal Geschwindigkeitsfaktor (voll ab 60 km/h). Unter der Startschwelle aus.
		/// </summary>
		private static bool NoWobble(TrainCar car)
		{
			try { return car.IsLoco || (car.carLivery != null && DV.ThingTypes.CarTypes.IsAnyLocoSlugTender(car.carLivery)); }
			catch { return car.IsLoco; }
		}

		private static float WobbleAmplitude(TrainCar car, float damage, Settings s)
		{
			if (damage < s.wobbleStartDamage / 100f)
				return 0f;

			float speedFactor = Mathf.InverseLerp(WOBBLE_MIN_SPEED, WOBBLE_FULL_SPEED, Cars.SpeedKmh(car));
			return Mathf.Clamp01(damage) * speedFactor;
		}

		/// <summary>Winkel aus einem Weg am Wagenende – damit lange Wagen nicht übertrieben ausschlagen.</summary>
		internal static float EndTravelToDegrees(float travelCm, float halfLength)
		{
			return Mathf.Atan2(travelCm / 100f, Mathf.Max(1f, halfLength)) * Mathf.Rad2Deg;
		}

		internal static void LateUpdate()
		{
			if (wobbling.Count == 0)
				return;

			var s = Main.Active;
			float dt = Time.deltaTime;
			float t = Time.time;

			for (int i = 0; i < wobbling.Count; i++)
			{
				var e = wobbling[i];
				if (e.car == null)
					continue;

				// sanft ein- und ausblenden
				e.amplitude = Mathf.MoveTowards(e.amplitude, e.targetAmplitude, dt * 0.5f);

				if (e.amplitude <= 0.0001f)
				{
					if (e.wobbleApplied)
						RestoreWobble(e);

					continue;
				}

				if (!EnsureTargets(e))
					continue;

				// nachgeladene Teile (Innenraum, Kupplung/Schläuche/Handbremse, Ladung) neu suchen
				if (Time.unscaledTime >= e.nextExternalScan)
					ScanExternal(e);

				float speedKmh = Cars.SpeedKmh(e.car);
				// schneller = häufiger (Stärke skaliert in WobbleAmplitude ebenfalls mit dem Tempo)
				float freqScale = Mathf.Lerp(0.5f, 1.6f, Mathf.InverseLerp(WOBBLE_MIN_SPEED, WOBBLE_FULL_SPEED, speedKmh));

				// Maximalwinkel je Achse; Wippen und Schwingen über den Weg am Wagenende
				float maxPitch = EndTravelToDegrees(s.wobblePitchCm, e.halfLength);
				float maxYaw = EndTravelToDegrees(s.wobbleYawCm, e.halfLength);
				float maxRoll = s.wobbleRollDeg;

				float pitch = Axis(ref e.phasePitch, dt, 1.10f * freqScale, t, e.seed, 0.30f) * maxPitch * e.amplitude;          // rot
				float roll = Axis(ref e.phaseRoll, dt, 0.80f * freqScale, t, e.seed + 17.3f, 0.25f) * maxRoll * e.amplitude;     // blau
				float yaw = Axis(ref e.phaseYaw, dt, 0.60f * freqScale, t, e.seed + 41.9f, 0.20f) * maxYaw * e.amplitude;        // grün

				Apply(e, Quaternion.Euler(pitch, yaw, roll));
			}
		}

		/// <summary>Sinus mit unregelmäßig schwankender Stärke und Frequenz (Perlin-Noise), −1..1.</summary>
		private static float Axis(ref float phase, float dt, float baseFreq, float t, float seed, float envSpeed)
		{
			float freqJitter = 0.75f + 0.5f * Mathf.PerlinNoise(t * 0.15f + seed, seed * 0.5f);
			phase = Mathf.Repeat(phase + dt * baseFreq * freqJitter, 1f);

			float envelope = 0.25f + 0.75f * Mathf.PerlinNoise(t * envSpeed + seed * 2.1f, seed);
			return Mathf.Sin(phase * 2f * Mathf.PI) * envelope;
		}

		/// <summary>
		/// Bewegt werden nur SICHTBARE Teile (Renderer), nie Collider:
		/// Collider am Wagen-Rigidbody jedes Frame zu verschieben zwingt PhysX zum Neuberechnen
		/// der Form – das kostet sehr viel Leistung und verfälscht die Fahrphysik.
		/// Erfasst werden die Modelle unter dem Wagen sowie die nachgeladenen Teile
		/// (Innenraum, Kupplung/Schläuche/Handbremse, Ladung), deren Wurzel das Spiel selbst
		/// mitführt – von diesen werden nur die Unterobjekte relativ zur Wurzel bewegt.
		/// </summary>
		private static bool EnsureTargets(Entry e)
		{
			if (e.targetsResolved)
				return e.targets != null && e.targets.Count > 0;

			e.targetsResolved = true;

			var car = e.car;
			var targets = new List<WobbleTarget>();
			e.targets = targets;
			collecting = e;
			CollectRoot(car.transform, targets);
			collecting = null;

			// Drehpunkt: Mitte zwischen den Drehgestellen, auf Höhe des Wagenbodens
			Vector3 f = car.FrontBogie != null ? car.transform.InverseTransformPoint(car.FrontBogie.transform.position) : new Vector3(0f, 0f, 4f);
			Vector3 r = car.RearBogie != null ? car.transform.InverseTransformPoint(car.RearBogie.transform.position) : new Vector3(0f, 0f, -4f);
			e.center = (f + r) * 0.5f;
			e.center.y += FLOOR_ABOVE_BOGIE;

			// halbe Wagenlänge über die Kupplungspunkte (sonst Drehgestellabstand + Überhang)
			float half = Mathf.Abs(f.z - r.z) * 0.5f + 2.5f;
			if (car.frontCoupler != null && car.rearCoupler != null)
			{
				float zf = car.transform.InverseTransformPoint(car.frontCoupler.transform.position).z;
				float zr = car.transform.InverseTransformPoint(car.rearCoupler.transform.position).z;
				half = Mathf.Max(Mathf.Abs(zf - e.center.z), Mathf.Abs(zr - e.center.z));
			}
			e.halfLength = Mathf.Max(2f, half);

			int hash = Cars.Key(car).GetHashCode();
			e.seed = (hash & 0xFFFF) / 997f;
			e.phasePitch = ((hash >> 4) & 0xFF) / 255f;
			e.phaseRoll = ((hash >> 12) & 0xFF) / 255f;
			e.phaseYaw = ((hash >> 20) & 0xFF) / 255f;

			ScanExternal(e);

			if (targets.Count == 0)
			{
				string livery = car.carLivery != null ? car.carLivery.id : car.name;
				if (reportedNoRoots.Add(livery))
					ModLog.Warn($"Damage wobble: no movable parts found on {livery}");

				return false;
			}

			if (ModLog.WheelOn)
				ModLog.Wheel($"Damage wobble on {car.ID}: {targets.Count} visual parts, half length {e.halfLength:F1} m");

			return true;
		}

		// Kupplungsteile (Kette, Haken, Spindel, Puffer, Bremsschläuche) schwingen als GANZE
		// Baugruppe mit dem Wagenkasten – inkl. ihrer Collider, sonst würden sichtbare und
		// greifbare Teile gegeneinander verrutschen ("Kupplung zerreißt"). Objekte mit Spiel-Logik
		// (Kupplung, Kupplungs-Scanner, Puffer-Steuerung, Joints) selbst bleiben stehen, ihre
		// Kinder werden bewegt; was das Spiel daran animiert, wird über die Grundstellung übernommen.
		private static readonly string[] fixedNameParts =
			{ "coupler", "coupling", "chain", "hook", "screw", "buffer", "hose", "airhose", "brakehose", "cock" };

		private static readonly HashSet<Transform> blocked = new HashSet<Transform>();
		private static readonly HashSet<Transform> mixed = new HashSet<Transform>();

		private static bool IsFixedPart(Transform t)
		{
			string n = t.name;
			for (int i = 0; i < fixedNameParts.Length; i++)
			{
				if (n.IndexOf(fixedNameParts[i], System.StringComparison.OrdinalIgnoreCase) >= 0)
					return true;
			}

			return t.GetComponent<ChainCouplerInteraction>() != null || t.GetComponent<Coupler>() != null
				|| t.GetComponent<ControlImplBase>() != null;
		}

		/// <summary>
		/// Bedienelemente (Handbremsrad, Löseventil-Griff …) hängen an eigenem Rigidbody mit Joint und
		/// eigenem Collider. Sie werden als Ganzes mitgedreht – das ist günstig (kein Collider des
		/// Wagen-Rigidbodys) und wird am Frame-Ende zurückgenommen, bevor die Physik rechnet.
		/// </summary>
		/// <summary>
		/// Gegenstände (Funkfernsteuerung, Werkzeug, Lampen …) sind im Spiel ebenfalls Bedienelemente
		/// (ItemBase erbt von ControlImplBase) und hängen oft unter dem Wagen. Sie dürfen nie wackeln –
		/// sonst pendelt z. B. die Fernsteuerung in der Hand.
		/// </summary>
		private static bool IsItem(Transform t)
		{
			if (t.GetComponentInParent<ItemBase>() != null
				|| t.GetComponentInParent<InventoryItemSpec>() != null
				|| t.GetComponentInParent<ItemSaveData>() != null)
				return true;
			var player = PlayerManager.PlayerTransform;
			return player != null && t.IsChildOf(player);
		}

		private static bool TryAddControl(Transform t, List<WobbleTarget> targets)
		{
			if (t.GetComponent<ControlImplBase>() == null)
				return false;
			if (IsItem(t))
				return true;   // erledigt: Gegenstand, nicht bewegen

			if (t.GetComponentInChildren<Renderer>(true) != null)
				targets.Add(new WobbleTarget { t = t, basePos = t.localPosition, baseRot = t.localRotation });
			return true;
		}

		/// <summary>Teilbäume unter <paramref name="root"/> einsammeln; Kupplungsteile und ihre Eltern werden zerlegt bzw. ausgelassen.</summary>
		private static void CollectRoot(Transform root, List<WobbleTarget> targets)
		{
			blocked.Clear();
			mixed.Clear();

			foreach (var t in root.GetComponentsInChildren<Transform>(true))
			{
				if (t == root || !IsFixedPart(t))
					continue;

				blocked.Add(t);
				for (var a = t.parent; a != null && a != root; a = a.parent)
				{
					if (!mixed.Add(a))
						break;
				}
			}

			CollectChildren(root, targets);

			blocked.Clear();
			mixed.Clear();
		}

		private static readonly List<Collider> colliderBuffer = new List<Collider>();

		/// <summary>
		/// Collider, der nicht mitwackeln darf: fest (kein Auslöser) UND Teil eines echten Physik-Körpers
		/// (Wagen-Rigidbody o. ä.) – dessen Form/Schwerpunkt würde sich sonst ändern. Collider des Innenraums
		/// (Kohlehaufen, Wasser im Tender …) hängen an einem kinematischen Körper oder an keinem und wackeln mit;
		/// am Frame-Ende wird ohnehin alles zurückgesetzt, bevor die Physik rechnet.
		/// </summary>
		private static bool Blocks(Collider? c)
		{
			if (c == null || c.isTrigger)
				return false;
			var rb = c.attachedRigidbody;
			return rb != null && !rb.isKinematic;
		}

		/// <summary>Blockierender Collider direkt an <paramref name="t"/>.</summary>
		private static bool HasSolidCollider(Transform t)
		{
			colliderBuffer.Clear();
			t.GetComponents(colliderBuffer);
			for (int i = 0; i < colliderBuffer.Count; i++)
				if (Blocks(colliderBuffer[i]))
					return true;
			return false;
		}

		/// <summary>Blockierender Collider irgendwo im Teilbaum.</summary>
		private static bool HasSolidColliderInChildren(Transform t)
		{
			colliderBuffer.Clear();
			t.GetComponentsInChildren(true, colliderBuffer);
			for (int i = 0; i < colliderBuffer.Count; i++)
				if (Blocks(colliderBuffer[i]))
					return true;
			return false;
		}

		private static bool HasLogic(Transform t)
		{
			return t.GetComponent<Coupler>() != null
				|| t.GetComponent<ChainCouplerInteraction>() != null
				|| t.GetComponent<Joint>() != null
				|| t.GetComponent("CouplingScanner") != null
				|| t.GetComponent("TrainBufferController") != null
				|| t.GetComponent("BufferControllerBase") != null;
		}

		/// <summary>Kupplungs-/Puffer-Baugruppe als Ganzes bewegen (Collider eingeschlossen).</summary>
		private static void CollectGroup(Transform t, List<WobbleTarget> targets)
		{
			if (TryAddControl(t, targets))
				return;

			var rb = t.GetComponentInChildren<Rigidbody>(true);
			bool physics = rb != null && !rb.isKinematic;

			if (HasLogic(t) || physics || t.GetComponentInChildren<Bogie>(true) != null)
			{
				for (int i = 0; i < t.childCount; i++)
				{
					var c = t.GetChild(i);
					var crb = c.GetComponent<Rigidbody>();
					if (crb != null && !crb.isKinematic)
						continue;   // echte Physik (z. B. Schlauch-Simulation) bleibt frei

					CollectGroup(c, targets);
				}

				return;
			}

			if (t.GetComponentInChildren<Renderer>(true) != null)
				targets.Add(new WobbleTarget { t = t, basePos = t.localPosition, baseRot = t.localRotation });
		}

		/// <summary>Kinder von <paramref name="parent"/> einsammeln (größte Teilbäume ohne Collider/Drehgestell).</summary>
		private static void CollectChildren(Transform parent, List<WobbleTarget> targets)
		{
			for (int i = 0; i < parent.childCount; i++)
				CollectNode(parent.GetChild(i), targets);
		}

		private static void CollectNode(Transform t, List<WobbleTarget> targets)
		{
			// Drehgestelle und echte Physik-Körper bleiben fest
			if (t.GetComponent<Bogie>() != null)
				return;

			if (TryAddControl(t, targets))
				return;

			if (t.GetComponent<ItemBase>() != null || t.GetComponent<InventoryItemSpec>() != null || t.GetComponent<ItemSaveData>() != null)
				return;   // Gegenstand

			if (blocked.Contains(t))
			{
				CollectGroup(t, targets);
				return;
			}

			if (mixed.Contains(t))
			{
				CollectChildren(t, targets);
				return;
			}

			var rb = t.GetComponent<Rigidbody>();
			if (rb != null && !rb.isKinematic)
				return;

			// Auslöser-Collider (Schaufelbereich der Kohle im Tender, Wasser-/Kohle-Füllstand, Interaktionsbereiche)
			// stoßen nichts an und dürfen mitwackeln – sonst blieben Kohle und Wasser im Tender stehen.
			bool hasCollider = HasSolidCollider(t);
			bool subtreeClean = !hasCollider
				&& !HasSolidColliderInChildren(t)
				&& t.GetComponentInChildren<Bogie>(true) == null;

			if (subtreeClean)
			{
				// nur, wenn darin überhaupt etwas zu sehen ist
				if (t.GetComponentInChildren<Renderer>(true) != null)
					targets.Add(new WobbleTarget { t = t, basePos = t.localPosition, baseRot = t.localRotation });

				return;
			}

			// gemischt: weiter zerlegen, Collider-Objekte selbst bleiben stehen –
			// ihr eigenes Modell (falls vorhanden) wackelt über eine Optik-Kopie mit
			TryAddProxy(t, targets);
			CollectChildren(t, targets);
		}

		/// <summary>Wagen, dessen Teile gerade eingesammelt werden (für die Stellvertreter-Liste).</summary>
		private static Entry? collecting;

		private static void TryAddProxy(Transform t, List<WobbleTarget> targets)
		{
			var mr = t.GetComponent<MeshRenderer>();
			var mf = t.GetComponent<MeshFilter>();
			if (mr == null || mf == null || t.parent == null || collecting == null)
				return;

			// Detailstufen-Gruppen nicht: die Kopie würde neben der gerade aktiven Stufe gezeichnet
			if (t.GetComponentInParent<LODGroup>() != null)
				return;

			var go = new GameObject(t.name + PROXY_SUFFIX);
			go.layer = t.gameObject.layer;
			go.transform.SetParent(t.parent, false);
			go.transform.localPosition = t.localPosition;
			go.transform.localRotation = t.localRotation;
			go.transform.localScale = t.localScale;

			var pf = go.AddComponent<MeshFilter>();
			pf.sharedMesh = mf.sharedMesh;
			var pr = go.AddComponent<MeshRenderer>();
			pr.sharedMaterials = mr.sharedMaterials;
			pr.shadowCastingMode = mr.shadowCastingMode;
			pr.receiveShadows = mr.receiveShadows;
			pr.enabled = false;   // erst beim Wackeln sichtbar

			collecting.proxies.Add(go);
			targets.Add(new WobbleTarget
			{
				t = go.transform,
				basePos = t.localPosition,
				baseRot = t.localRotation,
				source = t,
				sourceRenderer = mr,
				sourceFilter = mf,
				proxyRenderer = pr,
				proxyFilter = pf,
			});
		}

		private const string PROXY_SUFFIX = "_PSRWobble";

		/// <summary>Kopie an das Original angleichen (Lage, Größe, Modell, Sichtbarkeit); false = Original weg.</summary>
		private static bool SyncProxy(WobbleTarget w)
		{
			var src = w.source;
			if (src == null || w.sourceRenderer == null || w.proxyRenderer == null)
			{
				if (w.proxyRenderer != null)
					w.proxyRenderer.enabled = false;
				return false;
			}

			var t = w.t;
			if (t.parent != src.parent)
				t.SetParent(src.parent, false);

			w.basePos = src.localPosition;
			w.baseRot = src.localRotation;
			if (t.localScale != src.localScale)
				t.localScale = src.localScale;
			if (w.proxyFilter != null && w.sourceFilter != null && w.proxyFilter.sharedMesh != w.sourceFilter.sharedMesh)
				w.proxyFilter.sharedMesh = w.sourceFilter.sharedMesh;

			bool visible = w.sourceRenderer.enabled && src.gameObject.activeInHierarchy;
			if (w.proxyRenderer.enabled != visible)
				w.proxyRenderer.enabled = visible;
			w.sourceRenderer.forceRenderingOff = true;
			return true;
		}

		/// <summary>Kopie aus, Original wieder sichtbar.</summary>
		private static void HideProxy(WobbleTarget w)
		{
			if (w.proxyRenderer != null)
				w.proxyRenderer.enabled = false;
			if (w.sourceRenderer != null)
				w.sourceRenderer.forceRenderingOff = false;
		}

		private static void DestroyProxies(Entry e)
		{
			if (e.targets != null)
				foreach (var w in e.targets)
					if (w.source != null)
						HideProxy(w);

			foreach (var go in e.proxies)
				if (go != null)
					Object.Destroy(go);
			e.proxies.Clear();
		}

		// -------------------------------------------------
		// Teile, die dem Wagen folgen, aber nicht darunter hängen
		// (Innenraum, Kupplung/Bremsschläuche/Handbremse, Ladung …)
		// -------------------------------------------------
		private static readonly Dictionary<System.Type, FieldInfo[]> objectFields = new Dictionary<System.Type, FieldInfo[]>();

		private static FieldInfo[] ObjectFields(System.Type type)
		{
			if (objectFields.TryGetValue(type, out var fields))
				return fields;

			var list = new List<FieldInfo>();
			for (var tp = type; tp != null && tp != typeof(MonoBehaviour); tp = tp.BaseType)
			{
				foreach (var fi in tp.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
				{
					if (fi.FieldType == typeof(GameObject) || fi.FieldType == typeof(Transform))
						list.Add(fi);
				}
			}

			fields = list.ToArray();
			objectFields[type] = fields;
			return fields;
		}

		private static readonly HashSet<Transform> targetSet = new HashSet<Transform>();

		/// <summary>
		/// Bedienelemente (Handbremsrad, Lösezug …) direkt suchen: Sie liegen in den Außen-Bedienteilen,
		/// die das Spiel erst lädt, wenn man nahe kommt – oft NACH dem ersten Einsammeln, unter einer
		/// schon bekannten Wurzel. Darum bei jedem Nachscan alle Bedienelemente prüfen und fehlende
		/// (nicht schon unter einem bewegten Teil) als eigenes Teil aufnehmen.
		/// </summary>
		private static void AddControls(Entry e)
		{
			var targets = e.targets;
			if (targets == null)
				return;

			// Gegenstände, die inzwischen unter einem bewegten Teil liegen, wieder herausnehmen
			for (int i = targets.Count - 1; i >= 0; i--)
			{
				var tt = targets[i].t;
				if (tt != null && (tt.GetComponent<ItemBase>() != null || tt.GetComponent<InventoryItemSpec>() != null))
				{
					RestoreTarget(targets[i]);
					targets.RemoveAt(i);
				}
			}

			targetSet.Clear();
			for (int i = 0; i < targets.Count; i++)
				if (targets[i].t != null)
					targetSet.Add(targets[i].t);

			var car = e.car;
			int added = 0;
			added += AddControlsUnder(car.transform, targets);
			if (car.loadedExternalInteractables != null) added += AddControlsUnder(car.loadedExternalInteractables.transform, targets);
			if (car.loadedDummyExternalInteractables != null) added += AddControlsUnder(car.loadedDummyExternalInteractables.transform, targets);
			if (car.interior != null) added += AddControlsUnder(car.interior, targets);

			if (added > 0 && ModLog.WheelOn)
				ModLog.Wheel($"Damage wobble on {car.ID}: {added} controls added (handbrake, brake release …)");
		}

		private static int AddControlsUnder(Transform root, List<WobbleTarget> targets)
		{
			int added = 0;
			foreach (var control in root.GetComponentsInChildren<ControlImplBase>(true))
			{
				var t = control.transform;
				if (control is ItemBase || IsItem(t))
					continue;
				bool covered = false;
				for (var a = t; a != null; a = a.parent)
				{
					if (targetSet.Contains(a)) { covered = true; break; }
					if (a == root) break;
				}
				if (covered || t.GetComponentInChildren<Renderer>(true) == null)
					continue;

				// schon erfasste Unterteile des Bedienelements nicht doppelt drehen
				for (int i = targets.Count - 1; i >= 0; i--)
				{
					var sub = targets[i].t;
					if (sub != null && sub != t && sub.IsChildOf(t))
					{
						RestoreTarget(targets[i]);
						targetSet.Remove(sub);
						targets.RemoveAt(i);
					}
				}

				targets.Add(new WobbleTarget { t = t, basePos = t.localPosition, baseRot = t.localRotation });
				targetSet.Add(t);
				added++;
			}
			return added;
		}

		private static void ScanExternal(Entry e)
		{
			e.nextExternalScan = Time.unscaledTime + 3f;

			var car = e.car;
			var carT = car.transform;
			var targets = e.targets;
			if (targets == null)
				return;

			targets.RemoveAll(w => w.t == null);
			e.externalRoots.RemoveWhere(x => x == null);

			foreach (var comp in car.GetComponents<MonoBehaviour>())
			{
				if (comp == null)
					continue;

				foreach (var fi in ObjectFields(comp.GetType()))
				{
					object? value;
					try { value = fi.GetValue(comp); }
					catch { continue; }

					Transform? root = value is GameObject go ? (go != null ? go.transform : null) : value as Transform;
					if (root == null || e.externalRoots.Contains(root))
						continue;

					// nur Szene-Objekte in der Nähe, nicht der Wagen selbst, nicht darunter oder darüber
					if (!root.gameObject.scene.IsValid() || root == carT || root.IsChildOf(carT) || carT.IsChildOf(root))
						continue;

					if ((root.position - carT.position).sqrMagnitude > 40f * 40f)
						continue;

					// schon über eine übergeordnete Wurzel erfasst?
					bool covered = false;
					foreach (var known in e.externalRoots)
					{
						if (known != null && root.IsChildOf(known)) { covered = true; break; }
					}

					if (covered)
						continue;

					// neue Wurzel liegt über bereits erfassten → deren Teile verwerfen
					var replaced = new List<Transform>();
					foreach (var known in e.externalRoots)
					{
						if (known != null && known.IsChildOf(root))
							replaced.Add(known);
					}

					foreach (var old in replaced)
					{
						e.externalRoots.Remove(old);
						for (int i = targets.Count - 1; i >= 0; i--)
						{
							if (targets[i].t != null && targets[i].t.IsChildOf(old))
							{
								RestoreTarget(targets[i]);
								targets.RemoveAt(i);
							}
						}
					}

					e.externalRoots.Add(root);

					// Die Wurzel führt das Spiel selbst mit; bewegt werden nur ihre Unterobjekte
					int before = targets.Count;
					collecting = e;
					CollectRoot(root, targets);
					collecting = null;

					if (ModLog.WheelOn)
						ModLog.Wheel($"Damage wobble on {car.ID}: '{root.name}' ({comp.GetType().Name}.{fi.Name}) → {targets.Count - before} visual parts");
				}
			}

			AddCargo(e);
			AddControls(e);

			if (ModLog.WheelOn)
				LogUncovered(e);
		}

		private static readonly HashSet<string> uncoveredLogged = new HashSet<string>();

		/// <summary>Debug: sichtbare Teile, die NICHT mitwackeln, mit Grund (einmal je Wagentyp).</summary>
		private static void LogUncovered(Entry e)
		{
			var car = e.car;
			string livery = car.carLivery != null ? car.carLivery.id : car.name;
			if (e.targets == null || !uncoveredLogged.Add(livery + "|" + e.externalRoots.Count))
				return;

			targetSet.Clear();
			foreach (var w in e.targets)
				if (w.t != null)
					targetSet.Add(w.t);

			var roots = new List<Transform> { car.transform };
			foreach (var r in e.externalRoots)
				if (r != null)
					roots.Add(r);

			var sb = new System.Text.StringBuilder();
			int n = 0;
			foreach (var root in roots)
			{
				foreach (var rend in root.GetComponentsInChildren<Renderer>(true))
				{
					var t = rend.transform;
					bool covered = false;
					for (var a = t; a != null; a = a.parent)
					{
						if (targetSet.Contains(a)) { covered = true; break; }
						if (a == root) break;
					}
					if (covered || rend.forceRenderingOff)
						continue;

					string why = t.GetComponentInParent<Bogie>() != null ? "bogie"
						: IsItem(t) ? "item"
						: HasSolidCollider(t) ? "solid collider"
						: IsFixedPart(t) ? "coupler part"
						: t.GetComponentInParent<Rigidbody>() is Rigidbody rb && !rb.isKinematic && rb.transform != car.transform ? "own physics"
						: "parent has collider";
					sb.Append("\n   ").Append(PartPath(t, root)).Append(" (").Append(why).Append(')');
					if (++n >= 60) break;
				}
				if (n >= 60) break;
			}

			if (n > 0)
				ModLog.Wheel($"Damage wobble on {livery}: {n} visible parts stay still:{sb}");
		}

		private static string PartPath(Transform t, Transform root)
		{
			var parts = new List<string>();
			for (var a = t; a != null; a = a.parent)
			{
				parts.Add(a.name);
				if (a == root) break;
			}
			parts.Reverse();
			return string.Join("/", parts);
		}

		/// <summary>
		/// Ladung als EIN starres Teil mitbewegen. Das Spiel setzt das Ladungsmodell erst beim Beladen in den
		/// Innenraum des Wagens (oft nach unserem ersten Einsammeln) und seine Meshes tragen eigene Collider –
		/// einzeln eingesammelt blieben Teile stehen oder fehlten ganz, die Ladung wackelte gegen den Wagen.
		/// </summary>
		private static void AddCargo(Entry e)
		{
			var targets = e.targets;
			var cmc = e.car.CargoModelController;
			var cargoGo = cmc != null ? cmc.GetCurrentCargoModel() : null;
			var cargo = cargoGo != null ? cargoGo.transform : null;
			if (targets == null || cargo == null)
				return;

			bool haveRoot = false;
			for (int i = targets.Count - 1; i >= 0; i--)
			{
				var t = targets[i].t;
				if (t == null)
					continue;
				if (t == cargo)
				{
					haveRoot = true;
					continue;
				}
				if (t.IsChildOf(cargo))
				{
					RestoreTarget(targets[i]);
					targets.RemoveAt(i);
				}
			}

			if (haveRoot)
				return;

			targets.Add(new WobbleTarget { t = cargo, basePos = cargo.localPosition, baseRot = cargo.localRotation });

			if (ModLog.WheelOn)
				ModLog.Wheel($"Damage wobble on {e.car.ID}: cargo '{cargo.name}' moves as one part");
		}

		/// <summary>
		/// Dreht alle Teile starr um den Drehpunkt (im Koordinatensystem des Wagens).
		/// Ausgangslage ist immer die gemerkte Grundstellung relativ zum Elternobjekt
		/// → kein Aufschaukeln, sauberes Zurücksetzen.
		/// </summary>
		private static void Apply(Entry e, Quaternion r)
		{
			var targets = e.targets;
			if (targets == null)
				return;

			var carT = e.car.transform;
			var player = PlayerManager.PlayerTransform;
			var carRot = carT.rotation;
			var invCarRot = Quaternion.Inverse(carRot);

			for (int i = 0; i < targets.Count; i++)
			{
				var w = targets[i];
				var t = w.t;
				if (t == null)
					continue;

				if (w.source != null || w.proxyRenderer != null)
				{
					// Stellvertreter: Grundstellung ist immer die aktuelle Stellung des Originals
					if (!SyncProxy(w))
						continue;
				}
				else
				{
					// in die Hand genommen / zum Spieler gewandert → nicht mitbewegen
					if (player != null && t.IsChildOf(player))
					{
						w.hasApplied = false;
						w.restored = false;
						continue;
					}

					// vom Spiel bewegt? → dessen Stellung ist die neue Grundstellung
					// (nach dem Zurücksetzen am Frame-Ende hat das Spiel diesen Frame von der
					// Grundstellung aus gerechnet – jede Abweichung ist also seine eigene Bewegung)
					bool movedByGame = w.restored
						? t.localPosition != w.basePos || t.localRotation != w.baseRot
						: w.hasApplied && (t.localPosition != w.appliedPos || t.localRotation != w.appliedRot);
					if (movedByGame)
					{
						w.basePos = t.localPosition;
						w.baseRot = t.localRotation;
					}
				}

				var parent = t.parent;
				if (parent == carT)
				{
					t.localPosition = e.center + r * (w.basePos - e.center);
					t.localRotation = r * w.baseRot;
				}
				else if (parent != null)
				{
					Vector3 relPos = carT.InverseTransformPoint(parent.TransformPoint(w.basePos));
					Quaternion relRot = invCarRot * parent.rotation * w.baseRot;
					t.position = carT.TransformPoint(e.center + r * (relPos - e.center));
					t.rotation = carRot * (r * relRot);
				}

				w.hasApplied = true;
				w.restored = false;
				w.appliedPos = t.localPosition;
				w.appliedRot = t.localRotation;
			}

			e.wobbleApplied = true;
		}

		/// <summary>
		/// Nach dem Rendern (Runner, WaitForEndOfFrame): alle gewackelten Teile zurück auf die
		/// Grundstellung. So sehen Physik (Bedienräder/Griffe mit eigenem Rigidbody und Joint),
		/// die IK der Kupplungskette und alle Spiel-Skripte im nächsten Frame die echte Stellung
		/// und rechnen nicht auf unserem Versatz weiter – das ließ die Kupplung unabhängig vom
		/// Wagen immer stärker schwingen. Gewackelt wird erst wieder in LateUpdate.
		/// </summary>
		internal static void EndOfFrame()
		{
			foreach (var e in entries.Values)
			{
				if (!e.wobbleApplied || e.targets == null)
					continue;

				var targets = e.targets;
				for (int i = 0; i < targets.Count; i++)
				{
					var w = targets[i];
					if (!w.hasApplied || w.t == null)
						continue;

					var t = w.t;
					if (t.localPosition == w.appliedPos && t.localRotation == w.appliedRot)
					{
						t.localPosition = w.basePos;
						t.localRotation = w.baseRot;
					}
					else
					{
						w.basePos = t.localPosition;
						w.baseRot = t.localRotation;
					}

					w.hasApplied = false;
					w.restored = true;
				}
			}
		}

		private static void RestoreTarget(WobbleTarget w)
		{
			if (w.proxyRenderer != null || w.source != null)
				HideProxy(w);

			if (w.t == null)
				return;

			// nur zurücksetzen, wenn das Spiel das Teil seitdem nicht selbst bewegt hat
			if (!w.hasApplied || (w.t.localPosition == w.appliedPos && w.t.localRotation == w.appliedRot))
			{
				w.t.localPosition = w.basePos;
				w.t.localRotation = w.baseRot;
			}

			w.hasApplied = false;
		}

		private static void RestoreWobble(Entry e)
		{
			if (e.targets != null)
			{
				for (int i = 0; i < e.targets.Count; i++)
					RestoreTarget(e.targets[i]);
			}

			e.wobbleApplied = false;
			e.amplitude = 0f;
		}

		internal static void RestoreAll()
		{
			foreach (var e in entries.Values)
			{
				StopAudio(e);
				DestroyAudio(e);

				if (e.wobbleApplied)
					RestoreWobble(e);
				DestroyProxies(e);
			}

			entries.Clear();
			candidates.Clear();
			wobbling.Clear();
		}

		internal static void Clear() => RestoreAll();
	}
}
