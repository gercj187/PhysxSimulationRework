using System;
using System.Collections.Generic;

namespace PhysxSimulationRework
{
	internal enum BrakeFaultKind { None, Apply, Release, Delay, Pressure, SelfVent }

	/// <summary>
	/// Bremsstörungen am Steuerventil, abhängig vom Wagenschaden.
	///
	/// Bei jedem Anlegen und jedem Lösen eines Wagens wird einmal gewürfelt:
	///  • Zustand 100–50 %: je 10 % Schaden <see cref="Settings.faultChanceHigh"/> (Standard 1 %)
	///  • Zustand unter 50 %: je weitere 10 % Schaden <see cref="Settings.faultChanceLow"/> (Standard 10 %)
	///  → Zustand 0 % = 5 × 1 % + 5 × 10 % = 55 %.
	/// Tritt eine Störung auf, wird eine der eingeschalteten, passenden Arten zufällig gewählt:
	///  Anlegen: gestörtes Anlegen/Lösen, verzögerte Reaktion, abweichender Vorratsdruck, dauerentlüftend
	///  Lösen (nur ohne Störung): gestörtes Lösen, verzögerte Reaktion
	/// gewichtet nach den eingestellten Anteilen. Sie gilt bis zum nächsten Anlegen.
	/// Der Lösezug behebt ein nicht lösendes oder überladenes Ventil.
	/// Läuft nur dort, wo die Bremse gerechnet wird (Host bzw. Einzelspieler); Clients bekommen das Ergebnis
	/// (Drücke, Bremsfaktor) über <see cref="BrakeSync"/> – die Störung ist also bei allen dieselbe.
	/// </summary>
	internal static class BrakeFaults
	{
		private static readonly System.Random rng = new System.Random();
		private static readonly List<BrakeFaultKind> pool = new List<BrakeFaultKind>(4);

		internal static double Rng() => rng.NextDouble();

		/// <summary>Störungschance 0..1 aus dem Schaden 0..1.</summary>
		internal static double Chance(float damage)
		{
			var s = Main.Active;
			if (!s.enableBrakeFaults)
				return 0;

			double d = Math.Max(0, Math.Min(1, damage));
			double high = Math.Min(d, 0.5) / 0.1 * s.faultChanceHigh / 100.0;
			double low = Math.Max(0, d - 0.5) / 0.1 * s.faultChanceLow / 100.0;
			return Math.Min(1, high + low);
		}

		private static readonly List<float> weights = new List<float>(5);

		/// <summary>
		/// Würfelt, ob und welche Störung auftritt. Die Art wird nach den eingestellten Anteilen gewählt
		/// (0 % = aus). Beim Lösen kommen nur „nicht lösen“ und „verzögert“ in Frage.
		/// </summary>
		internal static BrakeFaultKind Roll(double chance, bool applying)
		{
			if (chance <= 0 || rng.NextDouble() >= chance)
				return BrakeFaultKind.None;

			var s = Main.Active;
			pool.Clear();
			weights.Clear();
			void Add(BrakeFaultKind k, float w) { if (w > 0f) { pool.Add(k); weights.Add(w); } }
			if (applying)
			{
				Add(BrakeFaultKind.Apply, s.faultWeightApply);
				Add(BrakeFaultKind.Release, s.faultWeightRelease);
				Add(BrakeFaultKind.Delay, s.faultWeightDelay);
				Add(BrakeFaultKind.Pressure, s.faultWeightPressure);
				Add(BrakeFaultKind.SelfVent, s.faultWeightSelfVent);
			}
			else
			{
				Add(BrakeFaultKind.Release, s.faultWeightRelease);
				Add(BrakeFaultKind.Delay, s.faultWeightDelay);
			}

			float total = 0f;
			for (int i = 0; i < weights.Count; i++) total += weights[i];
			if (total <= 0f)
				return BrakeFaultKind.None;

			double r = rng.NextDouble() * total;
			for (int i = 0; i < pool.Count; i++)
			{
				r -= weights[i];
				if (r <= 0)
					return pool[i];
			}
			return pool[pool.Count - 1];
		}

		// ---- Anzeige im Overlay ----
		private static readonly Dictionary<TrainCar, bool> active = new Dictionary<TrainCar, bool>();

		internal static void SetActive(TrainCar car, bool on)
		{
			if (car == null) return;
			if (on) active[car] = true;
			else active.Remove(car);
		}

		internal static bool IsActive(TrainCar car) => car != null && active.ContainsKey(car);

		internal static void Clear() => active.Clear();

		internal static void Log(string? carId, BrakeFaultKind kind, bool applying, double value)
		{
			if (!ModLog.BrakepipeOn)
				return;

			string what = kind switch
			{
				BrakeFaultKind.Apply => value <= 0 ? "does not apply" : $"applies only {value * 100:F0} %",
				BrakeFaultKind.Release => applying ? "will not release fully" : $"does not release fully (holds {value:F2} bar)",
				BrakeFaultKind.SelfVent => "cylinder vents itself after applying",
				BrakeFaultKind.Delay => "reacts 50 % slower",
				BrakeFaultKind.Pressure => $"reservoir pressure off by {(value - 1) * 100:+0;-0} %{(value > 1 ? " (overcharged)" : "")}",
				_ => "?"
			};
			ModLog.Brakepipe($"Brake fault on {carId ?? "?"} while {(applying ? "applying" : "releasing")}: {what}");
		}
	}
}
