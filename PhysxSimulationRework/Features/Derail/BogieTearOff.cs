using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using UnityEngine;
using DV;
using DV.CabControls;
using DV.Damage;
using DV.Simulation.Brake;
using DV.Simulation.Cars;
using DV.Utils;
using DV.VFX;
using DV.Wheels;

namespace PhysxSimulationRework
{
	/// <summary>
	/// Drehgestelle reißen ab: Entgleist ein Wagen schneller als 25 km/h, kann (je Drehgestell) das Drehgestell
	/// abgerissen werden und wird ein eigenes Physik-Teil.
	///
	///  • NUR durch Kraft, nicht durch die Entgleisung selbst: Stöße auf einen entgleisten Wagen ab der
	///    eingestellten Kraft (Einstellung bogieTearForceKN) reißen das Drehgestell ab, das dem Aufprall am
	///    nächsten ist – Chance 8 % an der Grenze, 80 % ab der vierfachen Kraft
	///  • Das echte Drehgestell wird unsichtbar (forceRenderingOff), genau an seiner Stelle entsteht eine Kopie
	///    (nur Optik + Kasten-Collider) mit der Geschwindigkeit des Wagens an diesem Punkt – kein Extra-Stoß
	///  • Die Kopie stößt an Gelände, Wagen (auch den eigenen, nach 1 s) und andere Teile
	///  • Der Entgleisungs-Collider des Wagens an diesem Ende ([colliders]/[bogies]/front bzw. rear) wird
	///    abgeschaltet → der Wagenkasten sackt dort auf den Boden
	///  • Aufgleisen setzt alles zurück (Kopie weg, Drehgestell sichtbar, Collider wieder an)
	///
	/// Multiplayer: Der Host entscheidet, OB und WELCHES Drehgestell abreißt, und schickt das an alle (auch an
	/// später Beitretende). Die Flugbahn rechnet jeder Rechner selbst – wo das Teil liegen bleibt, kann leicht
	/// abweichen. Nicht gespeichert: nach dem Laden sind alle Drehgestelle wieder dran.
	/// </summary>
	internal static class BogieTearOff
	{
		private const float DEBRIS_MASS = 3500f;   // kg
		private const float CHECK_INTERVAL = 0.25f;

		// Stoßkraft auf einen entgleisten Wagen: ab der eingestellten Kraft wird gewürfelt,
		// volle Chance ab dem Vierfachen
		private const float IMPACT_FULL_FACTOR = 4f;
		private const float IMPACT_MAX_CHANCE = 0.8f;
		private const float IMPACT_COOLDOWN = 0.3f;

		private static readonly System.Random rng = new System.Random();

		// ---- Host: was abgerissen ist (für Spieler, die später beitreten) ----
		private static readonly Dictionary<string, int> hostTorn = new Dictionary<string, int>();

		// ---- lokal angewendet ----
		private sealed class Part
		{
			public int index;
			public PartDebris.Piece? piece;
			public readonly List<Collider> disabled = new List<Collider>();
		}

		private sealed class Torn
		{
			public TrainCar car = null!;
			public string key = "";
			public int mask;
			public float created;
			public readonly List<Part> parts = new List<Part>();
		}

		private struct Pending
		{
			public string key;
			public int mask;
			public bool fly;
			public float since;
		}

		private static readonly Dictionary<TrainCar, Torn> applied = new Dictionary<TrainCar, Torn>();
		private static readonly List<Pending> pending = new List<Pending>();
		private static readonly List<TrainCar> finished = new List<TrainCar>();
		private static float checkTimer;

		// =================================================
		// Client: vom Host
		// =================================================
		internal static void ApplyRemote(string key, int mask) => Queue(key, mask, fly: true);

		internal static void ApplySnapshot(string data)
		{
			if (string.IsNullOrEmpty(data))
				return;

			foreach (var entry in data.Split('|'))
			{
				int sep = entry.LastIndexOf(':');
				if (sep <= 0 || !int.TryParse(entry.Substring(sep + 1), out int mask))
					continue;
				Queue(entry.Substring(0, sep), mask, fly: false);
			}
		}

		internal static string Snapshot()
		{
			var sb = new StringBuilder();
			foreach (var pair in hostTorn)
			{
				if (sb.Length > 0)
					sb.Append('|');
				sb.Append(pair.Key).Append(':').Append(pair.Value);
			}
			return sb.ToString();
		}

		private static void Queue(string key, int mask, bool fly)
		{
			pending.Add(new Pending { key = key, mask = mask, fly = fly, since = Time.unscaledTime });
		}

		// =================================================
		// Runner, jedes Frame
		// =================================================
		internal static void Tick()
		{
			if (pending.Count > 0)
				ProcessPending();

			checkTimer += Time.deltaTime;
			if (checkTimer < CHECK_INTERVAL || applied.Count == 0)
				return;
			checkTimer = 0f;

			finished.Clear();
			foreach (var pair in applied)
			{
				var car = pair.Key;
				var torn = pair.Value;

				// Wagen gelöscht oder wieder aufgegleist → zurücksetzen
				if (car == null || (!car.derailed && Time.time - torn.created > 2f))
				{
					finished.Add(car!);
					continue;
				}

				foreach (var part in torn.parts)
					Maintain(part);
			}

			foreach (var car in finished)
			{
				if (applied.TryGetValue(car, out var torn))
				{
					Restore(torn);
					hostTorn.Remove(torn.key);
				}
				applied.Remove(car);
			}
		}

		private static readonly Dictionary<string, TrainCar> carsByKey = new Dictionary<string, TrainCar>();
		private static readonly List<Pending> keep = new List<Pending>();

		private static void ProcessPending()
		{
			carsByKey.Clear();
			foreach (var car in Cars.All)
				if (car != null)
					carsByKey[Cars.Key(car)] = car;

			keep.Clear();
			float now = Time.unscaledTime;

			foreach (var p in pending)
			{
				if (!carsByKey.TryGetValue(p.key, out var car))
				{
					if (now - p.since < 10f)
						keep.Add(p);   // Wagen beim Client noch nicht gespawnt
					continue;
				}

				// Entgleisung kommt beim Client evtl. erst kurz nach dem Paket an
				if (!car.derailed)
				{
					if (now - p.since < 5f)
						keep.Add(p);
					continue;
				}

				Apply(car, p.key, p.mask, p.fly);
			}

			pending.Clear();
			pending.AddRange(keep);
		}

		// =================================================
		// Abreißen (auf jedem Rechner)
		// =================================================
		private static void Apply(TrainCar car, string key, int mask, bool fly)
		{
			if (!applied.TryGetValue(car, out var torn))
			{
				torn = new Torn { car = car, key = key, created = Time.time };
				applied[car] = torn;
			}

			var bogies = car.Bogies;
			if (bogies == null)
				return;

			for (int i = 0; i < bogies.Length && i < 16; i++)
			{
				int bit = 1 << i;
				if ((mask & bit) == 0 || (torn.mask & bit) != 0 || bogies[i] == null)
					continue;

				torn.mask |= bit;
				try
				{
					var part = TearOff(car, bogies[i], i, key, fly);
					if (part != null)
						torn.parts.Add(part);
				}
				catch (Exception ex)
				{
					ModLog.Warn($"Tearing off bogie {i} of {car.ID} failed: {ex.Message}");
				}
			}
		}

		private static Part? TearOff(TrainCar car, Bogie bogie, int index, string key, bool fly)
		{
			var part = new Part { index = index };

			// Entgleisungs-Collider an diesem Ende aus → Wagenkasten sackt ab; deren Ebene nimmt auch die Kopie
			int layer = DropCarEnd(car, bogie, part);

			part.piece = PartDebris.Spawn(car, bogie.transform, $"PSR_BogieDebris_{car.ID}_{index}", DEBRIS_MASS, layer, fly);
			if (part.piece == null)
			{
				ModLog.Warn($"Bogie {index} of {car.ID}: nothing visible to tear off");
				foreach (var c in part.disabled)
					if (c != null)
						c.enabled = true;
				return null;
			}

			if (ModLog.DerailOn)
				ModLog.Derail($"Bogie {index} of {car.ID}: debris spawned on layer {(layer >= 0 ? layer : 0)}, {part.piece.hidden.Count} original renderers hidden");
			return part;
		}

		/// <summary>
		/// Schaltet die Entgleisungs-Collider ([colliders]/[bogies]/front bzw. rear) an diesem Ende ab.
		/// Gibt deren Ebene zurück (stößt an Gelände und Wagen) – die nimmt auch die Kopie.
		/// </summary>
		private static int DropCarEnd(TrainCar car, Bogie bogie, Part part)
		{
			FindColliderRoots(car, out var bogiesRoot, out var collisionRoot);
			if (bogiesRoot == null)
			{
				ModLog.Warn($"Bogie {part.index} of {car.ID}: [colliders]/[bogies] not found - car end stays up");
				return -1;
			}

			// Sicherheit: kann der Wagenkasten ([collision]) überhaupt auf dem Gelände liegen?
			int terrain = LayerMask.NameToLayer("Terrain");
			bool bodyHitsGround = false;
			if (collisionRoot != null)
			{
				foreach (var c in collisionRoot.GetComponentsInChildren<Collider>(true))
				{
					if (c != null && !c.isTrigger && (terrain < 0 || !Physics.GetIgnoreLayerCollision(c.gameObject.layer, terrain)))
					{
						bodyHitsGround = true;
						break;
					}
				}
			}

			// Die Collider können als Kinder (front/rear) oder direkt an [bogies] hängen: jeden dem Drehgestell
			// zuordnen, dem er entlang des Wagens am nächsten liegt
			var carT = car.transform;
			var bogies = car.Bogies;
			float myZ = carT.InverseTransformPoint(bogie.transform.position).z;
			int layer = -1;
			var names = new List<string>();

			foreach (var c in bogiesRoot.GetComponentsInChildren<Collider>(true))
			{
				if (c == null || c.isTrigger)
					continue;

				float z = carT.InverseTransformPoint(ColliderCenter(c)).z;
				float myDist = Mathf.Abs(z - myZ);
				bool mine = true;
				foreach (var other in bogies)
				{
					if (other == null || other == bogie)
						continue;
					if (Mathf.Abs(z - carT.InverseTransformPoint(other.transform.position).z) < myDist)
					{
						mine = false;
						break;
					}
				}
				if (!mine)
					continue;

				layer = c.gameObject.layer;
				names.Add(c.name + ":" + c.GetType().Name);
				if (bodyHitsGround && c.enabled)
				{
					c.enabled = false;
					part.disabled.Add(c);
				}
			}

			if (layer < 0)
			{
				var any = bogiesRoot.GetComponentInChildren<Collider>(true);
				if (any != null)
					layer = any.gameObject.layer;
			}

			if (ModLog.DerailOn)
				ModLog.Derail(bodyHitsGround
					? $"Bogie {part.index} of {car.ID}: {part.disabled.Count} collider(s) off ({string.Join(", ", names)}) - car end drops"
					: $"Bogie {part.index} of {car.ID}: car body does not collide with terrain - its end stays up");

			return layer;
		}

		/// <summary>Mitte eines Colliders in Weltkoordinaten (auch wenn er gerade aus ist).</summary>
		private static Vector3 ColliderCenter(Collider c)
		{
			switch (c)
			{
				case BoxCollider b: return b.transform.TransformPoint(b.center);
				case SphereCollider sc: return sc.transform.TransformPoint(sc.center);
				case CapsuleCollider cc: return cc.transform.TransformPoint(cc.center);
				case MeshCollider mc when mc.sharedMesh != null: return mc.transform.TransformPoint(mc.sharedMesh.bounds.center);
				default: return c.transform.position;
			}
		}

		private static readonly System.Reflection.FieldInfo? carCollidersField = AccessTools.Field(typeof(TrainCar), "carColliders");

		/// <summary>
		/// [colliders]/[bogies] und [collision] des Wagens. Das Spiel hängt [colliders] nicht immer direkt unter
		/// den Wagen – darum zuerst über TrainCarColliders (Felder bogiesRoot/collisionRoot), sonst per Namen.
		/// </summary>
		internal static void FindColliderRoots(TrainCar car, out Transform? bogies, out Transform? collision)
		{
			bogies = null;
			collision = null;
			try
			{
				var tcc = carCollidersField?.GetValue(car) as Component;
				if (tcc != null)
				{
					var tr = Traverse.Create(tcc);
					bogies = (tr.Field("bogiesRoot").GetValue() as Component)?.transform;
					collision = (tr.Field("collisionRoot").GetValue() as Component)?.transform;
				}
			}
			catch { }

			if (bogies == null || collision == null)
			{
				foreach (var t in car.GetComponentsInChildren<Transform>(true))
				{
					if (t.parent == null || t.parent.name != "[colliders]")
						continue;
					if (bogies == null && t.name == "[bogies]") bogies = t;
					else if (collision == null && t.name == "[collision]") collision = t;
				}
			}
		}

		private static void Maintain(Part part)
		{
			if (part.piece != null)
				PartDebris.Maintain(part.piece);
		}

		private static void Restore(Torn torn)
		{
			foreach (var part in torn.parts)
			{
				PartDebris.Destroy(part.piece);
				part.piece = null;

				foreach (var c in part.disabled)
					if (c != null)
						c.enabled = true;
			}
			torn.parts.Clear();
		}

		// =================================================
		// Spätere Treffer (Host): ein schon entgleister Wagen verliert bei harten Stößen Drehgestelle
		// =================================================
		private static readonly Dictionary<TrainCar, float> lastImpact = new Dictionary<TrainCar, float>();

		internal static void OnDerailedCollision(TrainCar car, Collision collision)
		{
			if (!Main.Enabled || !Main.Active.enableBogieTearOff || !Net.IsAuthority || car == null || !car.derailed || car.rb == null)
				return;

			float mass = car.rb.mass;
			if (mass <= 0f)
				return;

			// Kraft des Stoßes = Impuls / Physik-Schritt (kN)
			float kN = collision.impulse.magnitude / Mathf.Max(0.001f, Time.fixedDeltaTime) / 1000f;
			float minKN = Mathf.Max(1f, Main.Active.bogieTearForceKN);
			if (kN < minKN)
				return;

			float now = Time.time;
			if (lastImpact.TryGetValue(car, out float last) && now - last < IMPACT_COOLDOWN)
				return;
			lastImpact[car] = now;
			if (lastImpact.Count > 256)
				lastImpact.Clear();

			var bogies = car.Bogies;
			if (bogies == null || bogies.Length == 0)
				return;

			// Drehgestell, dessen Ende dem Aufprall am nächsten liegt (und das noch dran ist)
			string key = Cars.Key(car);
			hostTorn.TryGetValue(key, out int mask);
			Vector3 point = collision.contactCount > 0 ? collision.GetContact(0).point : car.transform.position;
			float pz = car.transform.InverseTransformPoint(point).z;
			int best = -1;
			float bestDist = float.MaxValue;
			for (int i = 0; i < bogies.Length && i < 16; i++)
			{
				if (bogies[i] == null || (mask & (1 << i)) != 0)
					continue;
				float d = Mathf.Abs(car.transform.InverseTransformPoint(bogies[i].transform.position).z - pz);
				if (d < bestDist) { bestDist = d; best = i; }
			}
			if (best < 0)
				return;

			float chance = Mathf.Lerp(0.1f, 1f, Mathf.InverseLerp(minKN, minKN * IMPACT_FULL_FACTOR, kN)) * IMPACT_MAX_CHANCE;
			if (rng.NextDouble() >= chance)
				return;

			mask |= 1 << best;
			hostTorn[key] = mask;

			if (ModLog.DerailOn)
				ModLog.Derail($"Bogie {best} of {car.ID} torn off by impact ({kN:0} kN, limit {minKN:0} kN, chance {chance * 100f:0} %)");

			Net.BroadcastBogieTear(key, mask);
			Apply(car, key, mask, fly: true);
		}

		internal static void Clear()
		{
			foreach (var torn in applied.Values)
				Restore(torn);
			applied.Clear();
			pending.Clear();
			hostTorn.Clear();
			carsByKey.Clear();
			lastImpact.Clear();
		}
	}

	[HarmonyPatch(typeof(DerailedParticles), "OnCollision")]
	internal static class BogieTearOff_Collision_Patch
	{
		private static AccessTools.FieldRef<DerailedParticles, TrainCar>? carRef;

		[HarmonyPrepare]
		private static bool Prepare()
		{
			try { carRef = AccessTools.FieldRefAccess<DerailedParticles, TrainCar>("car"); return true; }
			catch (Exception ex) { ModLog.Warn($"Bogie tear-off by impact disabled: {ex.Message}"); return false; }
		}

		private static void Prefix(DerailedParticles __instance, Collision collision, bool becausePause)
		{
			if (becausePause || collision == null || __instance == null || carRef == null)
				return;
			try { BogieTearOff.OnDerailedCollision(carRef(__instance), collision); }
			catch (Exception ex) { ModLog.Warn($"Bogie tear-off by impact: {ex.Message}"); }
		}
	}
}
