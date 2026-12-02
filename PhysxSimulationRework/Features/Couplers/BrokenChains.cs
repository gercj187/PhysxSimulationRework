using System;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json.Linq;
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
	/// Gebrochene Schraubenkupplungen.
	///
	/// • Pro Fahrzeug (Lok und Wagen) ein Flag für vorne (1) und hinten (2).
	/// • Eine Kette kann nur einmal brechen; die gebrochene Kette wird ausgeblendet
	///   (nur die Schraubenkupplung "ChainPart_01" samt Unterobjekten, nicht der Zughaken).
	/// • Hängt eine gebrochene Kette im Haken oder sind beide Ketten einer Stelle gebrochen,
	///   wird entkuppelt; Selbstkuppeln wird an gebrochenen Seiten gesperrt.
	/// • Verbessert sich der Zustand des Fahrzeugs (egal wodurch: Werkstatt-Mod, Pitstop …),
	///   sind seine Ketten wieder heil.
	/// • Speicherung im eigenen Bereich des Spielstands, im Multiplayer entscheidet nur der Host
	///   und sendet den Zustand an alle Clients.
	/// </summary>
	internal static class BrokenChains
	{
		internal const int FRONT = 1;
		internal const int REAR = 2;

		private const string SaveKey = "brokenChains";
		private const float VISUAL_RANGE = 250f;

		/// <summary>Kartenschlüssel (CarGUID) → Flags.</summary>
		private static readonly Dictionary<string, int> flags = new Dictionary<string, int>();

		/// <summary>Niedrigster seit dem Bruch gesehener Zustand (Schaden 0..1 → höchster Wert).</summary>
		private static readonly Dictionary<string, float> worstDamage = new Dictionary<string, float>();

		private static readonly Dictionary<string, TrainCar> carByKey = new Dictionary<string, TrainCar>();

		private sealed class HiddenChain
		{
			public Transform? root;
			public readonly List<Renderer> renderers = new List<Renderer>();
			public readonly List<Collider> colliders = new List<Collider>();
		}

		private static readonly Dictionary<Coupler, HiddenChain> hidden = new Dictionary<Coupler, HiddenChain>();
		private static readonly Dictionary<Coupler, bool> originalPreventAutoCouple = new Dictionary<Coupler, bool>();

		private static readonly List<string> tmpKeys = new List<string>();
		private static readonly List<Coupler> tmpCouplers = new List<Coupler>();

		// -------------------------------------------------
		// Abfragen
		// -------------------------------------------------
		internal static int FlagFor(Coupler coupler) => coupler.isFrontCoupler ? FRONT : REAR;

		internal static bool IsBroken(Coupler? coupler)
		{
			if (coupler == null || coupler.train == null)
				return false;

			return flags.TryGetValue(Cars.Key(coupler.train), out int f) && (f & FlagFor(coupler)) != 0;
		}

		// -------------------------------------------------
		// Bruch (nur Autorität)
		// -------------------------------------------------
		internal static void MarkBroken(Coupler coupler)
		{
			if (!Net.IsAuthority || coupler == null || coupler.train == null)
				return;

			var car = coupler.train;
			string key = Cars.Key(car);
			int bit = FlagFor(coupler);

			flags.TryGetValue(key, out int f);
			if ((f & bit) != 0)
				return;

			f |= bit;
			flags[key] = f;
			carByKey[key] = car;

			// Bezugspunkt für die Reparaturerkennung: Zustand direkt nach dem Bruch
			worstDamage[key] = Cars.Damage01(car);

			if (ModLog.CouplerOn) ModLog.Coupler($"Chain BROKEN | Car={car.ID} | {(bit == FRONT ? "front" : "rear")}");

			Net.BroadcastChainState(key, f);
		}

		private static void Repair(string key, TrainCar? car)
		{
			flags.Remove(key);
			worstDamage.Remove(key);

			if (car != null)
			{
				RestorePreventAutoCouple(car.frontCoupler);
				RestorePreventAutoCouple(car.rearCoupler);
				Show(car.frontCoupler);
				Show(car.rearCoupler);
			}

			if (ModLog.CouplerOn) ModLog.Coupler($"Chains REPAIRED | Car={car?.ID ?? key}");

			Net.BroadcastChainState(key, 0);
		}

		// -------------------------------------------------
		// Regelmäßiger Durchlauf (Runner, alle 0,5 s)
		// -------------------------------------------------
		internal static void Tick()
		{
			var s = Main.Active;

			if (!s.enableBrokenChains)
			{
				if (hidden.Count > 0)
					ShowAll();

				return;
			}

			if (flags.Count == 0)
			{
				if (hidden.Count > 0)
					ShowAll();

				return;
			}

			Vector3 playerPos = PlayerManager.PlayerTransform != null ? PlayerManager.PlayerTransform.position : Vector3.zero;
			bool authority = Net.IsAuthority;

			tmpKeys.Clear();
			tmpKeys.AddRange(flags.Keys);

			for (int i = 0; i < tmpKeys.Count; i++)
			{
				string key = tmpKeys[i];
				var car = ResolveCar(key);

				if (car == null)
					continue;

				int f = flags[key];

				if (authority && CheckRepair(key, car, s))
					continue;

				ProcessSide(car.frontCoupler, (f & FRONT) != 0, authority, playerPos);
				ProcessSide(car.rearCoupler, (f & REAR) != 0, authority, playerPos);
			}

			// ausgeblendete Ketten, deren Flag nicht mehr gesetzt ist, wieder zeigen
			tmpCouplers.Clear();
			foreach (var c in hidden.Keys)
			{
				if (c == null || !IsBroken(c))
					tmpCouplers.Add(c!);
			}

			for (int i = 0; i < tmpCouplers.Count; i++)
				Show(tmpCouplers[i]);
		}

		private static TrainCar? ResolveCar(string key)
		{
			if (carByKey.TryGetValue(key, out var car) && car != null)
				return car;

			var all = Cars.All;
			for (int i = 0; i < all.Count; i++)
			{
				if (Cars.Key(all[i]) == key)
				{
					carByKey[key] = all[i];
					return all[i];
				}
			}

			carByKey.Remove(key);
			return null;
		}

		/// <summary>Zustand verbessert → Ketten repariert.</summary>
		private static bool CheckRepair(string key, TrainCar car, Settings s)
		{
			if (car.CarDamage == null)
				return false;

			float damage = car.CarDamage.DamagePercentage;

			if (!worstDamage.TryGetValue(key, out float worst))
			{
				worstDamage[key] = damage;
				return false;
			}

			// weiterer Schaden verschiebt den Bezugspunkt
			if (damage > worst)
			{
				worstDamage[key] = damage;
				return false;
			}

			float threshold = Mathf.Max(0.0001f, s.chainRepairThreshold / 100f);

			if (worst - damage >= threshold)
			{
				Repair(key, car);
				return true;
			}

			return false;
		}

		private static void ProcessSide(Coupler coupler, bool broken, bool authority, Vector3 playerPos)
		{
			if (coupler == null)
				return;

			if (!broken)
			{
				Show(coupler);
				return;
			}

			if (authority)
				Enforce(coupler);

			var car = coupler.train;
			if (car != null && (car.transform.position - playerPos).sqrMagnitude <= VISUAL_RANGE * VISUAL_RANGE)
				Hide(coupler);
		}

		/// <summary>
		/// Gebrochene Kette darf nicht im Haken hängen; zwei gebrochene Ketten an einer
		/// Stelle können nicht gekuppelt sein. Selbstkuppeln an gebrochenen Seiten sperren.
		/// </summary>
		private static void Enforce(Coupler coupler)
		{
			if (!originalPreventAutoCouple.ContainsKey(coupler))
				originalPreventAutoCouple[coupler] = coupler.preventAutoCouple;

			coupler.preventAutoCouple = true;

			if (!coupler.IsCoupled())
				return;

			var other = coupler.coupledTo;
			var chainOwner = Cars.ChainOwner(coupler);
			bool brokenChainInUse = chainOwner == coupler;
			bool bothBroken = IsBroken(other);

			if (!brokenChainInUse && !bothBroken)
				return;

			if (ModLog.CouplerOn)
				ModLog.Coupler($"Uncoupling {coupler.train?.ID} ({(coupler.isFrontCoupler ? "front" : "rear")}): {(bothBroken ? "both chains broken" : "broken chain in use")}");

			// playAudio, calledOnOtherCoupler, dueToBrokenCouple, viaChainInteraction
			CockGuard.OwnUncouple = true;
			try { coupler.Uncouple(true, false, false, false); }
			finally { CockGuard.OwnUncouple = false; }
		}

		private static void RestorePreventAutoCouple(Coupler coupler)
		{
			if (coupler == null)
				return;

			if (originalPreventAutoCouple.TryGetValue(coupler, out bool original))
			{
				coupler.preventAutoCouple = original;
				originalPreventAutoCouple.Remove(coupler);
			}
		}

		// -------------------------------------------------
		// Ausblenden / Einblenden (läuft bei allen Spielern)
		// -------------------------------------------------
		private static void Hide(Coupler coupler)
		{
			var script = coupler.ChainScript;
			if (script == null)
				return;

			// Der Ketten-Teil liegt im nachgeladenen Fahrzeug-Inneren und wird bei Annäherung
			// neu aufgebaut → dann neu suchen. Außerdem kann das Spiel Renderer selbst wieder
			// einschalten (Zustandswechsel der Kette) → bei jedem Durchlauf nachziehen.
			if (!hidden.TryGetValue(coupler, out var h) || h.root == null)
			{
				var root = FindChainRoot(script.transform);
				if (root == null)
				{
					if (ModLog.CouplerOn) ModLog.Coupler($"ChainPart_01 not found under {script.transform.name}");
					return;
				}

				h = new HiddenChain { root = root };
				hidden[coupler] = h;
			}

			foreach (var r in h.root!.GetComponentsInChildren<Renderer>(true))
			{
				if (r != null && r.enabled)
				{
					r.enabled = false;
					if (!h.renderers.Contains(r))
						h.renderers.Add(r);
				}
			}

			// ohne Collider kann die gebrochene Kette nicht mehr gegriffen werden
			foreach (var col in h.root.GetComponentsInChildren<Collider>(true))
			{
				if (col != null && col.enabled)
				{
					col.enabled = false;
					if (!h.colliders.Contains(col))
						h.colliders.Add(col);
				}
			}
		}

		private static void Show(Coupler coupler)
		{
			if (coupler == null || !hidden.TryGetValue(coupler, out var h))
				return;

			foreach (var r in h.renderers)
				if (r != null) r.enabled = true;

			foreach (var c in h.colliders)
				if (c != null) c.enabled = true;

			hidden.Remove(coupler);
		}

		internal static void ShowAll()
		{
			tmpCouplers.Clear();
			tmpCouplers.AddRange(hidden.Keys);

			for (int i = 0; i < tmpCouplers.Count; i++)
			{
				var c = tmpCouplers[i];

				if (c != null)
				{
					Show(c);
				}
				else
				{
					hidden.Remove(c!);
				}
			}

			foreach (var pair in originalPreventAutoCouple)
			{
				if (pair.Key != null)
					pair.Key.preventAutoCouple = pair.Value;
			}

			originalPreventAutoCouple.Clear();
		}

		/// <summary>
		/// Pfad laut Szene: ChainCoupler/drawgear pivot/CarHook/ChainPart_01/...
		/// Gesucht wird unter dem Ketten-Skript und bis zu zwei Ebenen darüber.
		/// </summary>
		private static Transform? FindChainRoot(Transform start)
		{
			var t = start;

			for (int level = 0; level < 3 && t != null; level++)
			{
				var found = FindDeep(t, "ChainPart_01");
				if (found != null)
					return found;

				t = t.parent;
			}

			return null;
		}

		private static Transform? FindDeep(Transform parent, string name)
		{
			if (parent.name == name)
				return parent;

			for (int i = 0; i < parent.childCount; i++)
			{
				var r = FindDeep(parent.GetChild(i), name);
				if (r != null)
					return r;
			}

			return null;
		}

		// -------------------------------------------------
		// Spielstand
		// -------------------------------------------------
		internal static void WriteSave(JObject target)
		{
			var obj = new JObject();

			foreach (var pair in flags)
			{
				if (pair.Value != 0)
					obj[pair.Key] = pair.Value;
			}

			target[SaveKey] = obj;
		}

		internal static void LoadFromSave()
		{
			flags.Clear();
			worstDamage.Clear();
			carByKey.Clear();

			var mine = SaveData.Read();
			if (mine?[SaveKey] is JObject obj)
			{
				foreach (var prop in obj.Properties())
				{
					int f = prop.Value.Type == JTokenType.Integer ? (int)prop.Value : 0;
					if (f != 0)
						flags[prop.Name] = f & (FRONT | REAR);
				}
			}

			if (flags.Count > 0)
				ModLog.Info($"Broken chains loaded: {flags.Count} vehicles");
		}

		internal static void Clear()
		{
			ShowAll();
			flags.Clear();
			worstDamage.Clear();
			carByKey.Clear();
			hidden.Clear();
		}

		// -------------------------------------------------
		// Multiplayer (Format: "guid=flags;guid=flags")
		// -------------------------------------------------
		internal static string Serialize()
		{
			var sb = new StringBuilder();

			foreach (var pair in flags)
			{
				if (pair.Value == 0)
					continue;

				if (sb.Length > 0)
					sb.Append(';');

				sb.Append(pair.Key).Append('=').Append(pair.Value);
			}

			return sb.ToString();
		}

		internal static void ApplySnapshot(string data)
		{
			flags.Clear();
			worstDamage.Clear();

			if (string.IsNullOrEmpty(data))
				return;

			foreach (var entry in data.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
			{
				int eq = entry.LastIndexOf('=');
				if (eq <= 0)
					continue;

				if (int.TryParse(entry.Substring(eq + 1), out int f) && f != 0)
					flags[entry.Substring(0, eq)] = f & (FRONT | REAR);
			}
		}

		internal static void ApplyRemote(string key, int f)
		{
			if (string.IsNullOrEmpty(key))
				return;

			if (f == 0)
			{
				flags.Remove(key);
				var car = ResolveCar(key);
				if (car != null)
				{
					Show(car.frontCoupler);
					Show(car.rearCoupler);
				}
			}
			else
			{
				flags[key] = f & (FRONT | REAR);
			}
		}
	}
}
