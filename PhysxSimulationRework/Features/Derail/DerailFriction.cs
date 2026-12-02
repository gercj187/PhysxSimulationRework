using System.Collections.Generic;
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
	/// Entgleiste Wagen graben sich ein: Solange ein entgleister Wagen auf dem Boden liegt, bremst ihn der
	/// Untergrund ab – statt dass er ewig über Gras oder einen Hang rutscht.
	///
	///  • Gras, Erde, Matsch (weich):     stark, bleibt nach wenigen Metern stecken, hält auch am Hang
	///  • Schotter, Gleisbett, Sand:      mittel
	///  • Fels, Asphalt, Beton (hart):    schwach, rutscht am weitesten
	///
	/// Bodenart: Gelände → vorherrschende Geländetextur unter dem Wagen, sonst Name des Colliders.
	/// Geprüft wird 4× pro Sekunde mit einem Strahl nach unten, gebremst in FixedUpdate.
	/// Läuft auf allen Rechnern mit den Host-Einstellungen (die Lage der Wagen gleicht die
	/// Multiplayer-Mod ohnehin vom Host ab) – kein eigenes Paket.
	/// </summary>
	internal static class DerailFriction
	{
		private const float SCAN_INTERVAL = 0.25f;

		// Verzögerung durch den Untergrund (m/s²); 50 km/h → weich ≈ 10 m, mittel ≈ 18 m, hart ≈ 28 m
		private const float DECEL_SOFT = 9f;
		private const float DECEL_MEDIUM = 5.5f;
		private const float DECEL_HARD = 3.5f;

		// Bis zu dieser Hangneigung bleibt ein (fast) stehender Wagen liegen
		private const float HOLD_SLOPE_SOFT = 40f;
		private const float HOLD_SLOPE_MEDIUM = 30f;
		private const float HOLD_SLOPE_HARD = 20f;

		private const float HOLD_SPEED = 0.4f;     // m/s
		private const float RAY_UP = 1.5f;         // Start über dem Schwerpunkt
		private const float GROUND_GAP = 2.8f;     // Schwerpunkt höchstens so hoch über dem Boden = liegt auf
		private const float ANGULAR_DAMPING = 1.5f; // 1/s, nur mit Bodenkontakt

		internal enum Surface { Soft, Medium, Hard }

		private sealed class Info
		{
			public TrainCar car = null!;
			public Rigidbody rb = null!;
			public bool grounded;
			public Vector3 normal = Vector3.up;
			public float slope;
			public Surface surface = Surface.Soft;
			public bool seen;
		}

		private static readonly Dictionary<TrainCar, Info> infos = new Dictionary<TrainCar, Info>();
		private static readonly List<Info> active = new List<Info>();
		private static readonly List<TrainCar> gone = new List<TrainCar>();
		private static readonly RaycastHit[] hits = new RaycastHit[16];
		private static float timer;

		/// <summary>Runner, jedes Frame.</summary>
		internal static void Tick()
		{
			if (!Main.Active.enableDerailFriction)
			{
				if (infos.Count > 0)
					Clear();
				return;
			}

			timer += Time.deltaTime;
			if (timer < SCAN_INTERVAL)
				return;
			timer = 0f;

			foreach (var info in infos.Values)
				info.seen = false;

			active.Clear();
			foreach (var car in Cars.All)
			{
				if (car == null || !car.derailed || car.rb == null)
					continue;

				if (!infos.TryGetValue(car, out var info))
				{
					info = new Info { car = car, rb = car.rb };
					infos[car] = info;
				}

				info.rb = car.rb;
				info.seen = true;
				Probe(info);
				active.Add(info);
			}

			gone.Clear();
			foreach (var pair in infos)
				if (!pair.Value.seen)
					gone.Add(pair.Key);
			foreach (var car in gone)
				infos.Remove(car);
		}

		/// <summary>Runner.FixedUpdate.</summary>
		internal static void FixedTick()
		{
			if (active.Count == 0 || !Main.Active.enableDerailFriction)
				return;

			float dt = Time.fixedDeltaTime;
			for (int i = 0; i < active.Count; i++)
			{
				var info = active[i];
				var rb = info.rb;
				if (!info.grounded || rb == null || info.car == null || !info.car.derailed || rb.isKinematic)
					continue;

				Brake(info, rb, dt);
			}
		}

		private static void Brake(Info info, Rigidbody rb, float dt)
		{
			Vector3 n = info.normal;
			Vector3 v = rb.velocity;
			Vector3 vt = v - n * Vector3.Dot(v, n);   // Bewegung entlang des Bodens
			float speed = vt.magnitude;

			float holdSlope = info.surface == Surface.Soft ? HOLD_SLOPE_SOFT
				: info.surface == Surface.Medium ? HOLD_SLOPE_MEDIUM : HOLD_SLOPE_HARD;

			// Drehen (Überschlagen/Schleudern) mit Bodenkontakt dämpfen
			rb.angularVelocity *= Mathf.Clamp01(1f - ANGULAR_DAMPING * dt);

			if (speed < HOLD_SPEED && info.slope <= holdSlope)
			{
				// steckt fest: Rest abbauen und die Hangabtriebskraft aufheben
				rb.velocity = v - vt;
				rb.AddForce(-Vector3.ProjectOnPlane(Physics.gravity, n), ForceMode.Acceleration);
				return;
			}

			if (speed < 0.001f)
				return;

			float decel = info.surface == Surface.Soft ? DECEL_SOFT
				: info.surface == Surface.Medium ? DECEL_MEDIUM : DECEL_HARD;

			// steiler als die Haltegrenze: der Boden hält nicht mehr ganz
			if (info.slope > holdSlope)
				decel *= 0.5f;

			float a = Mathf.Min(decel, speed / dt);   // nie rückwärts schieben
			rb.AddForce(-vt / speed * a, ForceMode.Acceleration);
		}

		private static void Probe(Info info)
		{
			var rb = info.rb;
			Vector3 origin = rb.worldCenterOfMass + Vector3.up * RAY_UP;
			int count = Physics.RaycastNonAlloc(origin, Vector3.down, hits, RAY_UP + GROUND_GAP + 1f,
				Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);

			int best = -1;
			float bestDist = float.MaxValue;
			for (int i = 0; i < count; i++)
			{
				var col = hits[i].collider;
				// Wagen, Bruchstücke, Gegenstände, Spieler haben einen Rigidbody – Boden und Welt nicht
				if (col == null || col.attachedRigidbody != null)
					continue;
				if (hits[i].distance < bestDist)
				{
					bestDist = hits[i].distance;
					best = i;
				}
			}

			if (best < 0 || bestDist - RAY_UP > GROUND_GAP)
			{
				info.grounded = false;
				return;
			}

			var hit = hits[best];
			info.grounded = true;
			info.normal = hit.normal.sqrMagnitude > 0.01f ? hit.normal.normalized : Vector3.up;
			info.slope = Vector3.Angle(info.normal, Vector3.up);
			info.surface = Classify(hit);
		}

		// -------------------------------------------------
		// Bodenart
		// -------------------------------------------------
		private static readonly string[] hardWords = { "rock", "cliff", "stone", "asphalt", "concrete", "road", "pavement", "tarmac", "cobble", "mountain", "platform" };
		private static readonly string[] mediumWords = { "gravel", "ballast", "sand", "pebble", "shingle", "scree" };

		private static readonly Dictionary<int, Surface> colliderCache = new Dictionary<int, Surface>();
		private static readonly Dictionary<string, Surface> layerCache = new Dictionary<string, Surface>();

		private static Surface Classify(RaycastHit hit)
		{
			var col = hit.collider;

			if (col is TerrainCollider)
				return TerrainSurface(hit.point);

			int id = col.GetInstanceID();
			if (colliderCache.TryGetValue(id, out var s))
				return s;

			if (DerailedParticlesFix.IsGravelCollider(col))
				s = Surface.Medium;
			else
			{
				string name = col.name;
				if (col.sharedMaterial != null)
					name += " " + col.sharedMaterial.name;
				if (col.transform.parent != null)
					name += " " + col.transform.parent.name;
				s = ByName(name, Surface.Medium);
			}

			if (colliderCache.Count > 4096)
				colliderCache.Clear();
			colliderCache[id] = s;
			return s;
		}

		private static Surface ByName(string name, Surface fallback)
		{
			string n = name.ToLowerInvariant();
			for (int i = 0; i < hardWords.Length; i++)
				if (n.Contains(hardWords[i]))
					return Surface.Hard;
			for (int i = 0; i < mediumWords.Length; i++)
				if (n.Contains(mediumWords[i]))
					return Surface.Medium;
			return fallback;
		}

		/// <summary>Vorherrschende Geländetextur am Punkt (die Collider-Kacheln haben eigene Daten ohne Texturen).</summary>
		private static Surface TerrainSurface(Vector3 point)
		{
			var terrain = TerrainAt(point);
			var data = terrain != null ? terrain.terrainData : null;
			if (data == null || data.alphamapLayers == 0)
				return Surface.Soft;

			try
			{
				Vector3 local = point - terrain!.transform.position;
				int x = Mathf.Clamp((int)(local.x / data.size.x * data.alphamapWidth), 0, data.alphamapWidth - 1);
				int z = Mathf.Clamp((int)(local.z / data.size.z * data.alphamapHeight), 0, data.alphamapHeight - 1);
				var map = data.GetAlphamaps(x, z, 1, 1);

				int layers = map.GetLength(2);
				int bestLayer = 0;
				float bestWeight = -1f;
				for (int i = 0; i < layers; i++)
				{
					if (map[0, 0, i] > bestWeight)
					{
						bestWeight = map[0, 0, i];
						bestLayer = i;
					}
				}

				var tl = data.terrainLayers;
				var layer = tl != null && bestLayer < tl.Length ? tl[bestLayer] : null;
				string key = layer != null
					? layer.name + (layer.diffuseTexture != null ? " " + layer.diffuseTexture.name : "")
					: "layer" + bestLayer;

				if (!layerCache.TryGetValue(key, out var s))
				{
					s = ByName(key, Surface.Soft);
					layerCache[key] = s;
					if (ModLog.DerailOn)
						ModLog.Derail($"Derail friction: terrain layer '{key}' counts as {s}");
				}

				return s;
			}
			catch
			{
				return Surface.Soft;
			}
		}

		private static Terrain? TerrainAt(Vector3 p)
		{
			var all = Terrain.activeTerrains;
			for (int i = 0; i < all.Length; i++)
			{
				var t = all[i];
				if (t == null || t.terrainData == null)
					continue;
				Vector3 o = t.transform.position;
				Vector3 size = t.terrainData.size;
				if (p.x >= o.x && p.x <= o.x + size.x && p.z >= o.z && p.z <= o.z + size.z)
					return t;
			}
			return null;
		}

		internal static void Clear()
		{
			infos.Clear();
			active.Clear();
			colliderCache.Clear();
			timer = 0f;
		}
	}
}
