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
	/// <summary>Gemeinsame Formel für Spiel und Vorschau-Tabelle im Settings-Menü.</summary>
	internal static class DerailMath
	{
		/// <returns>Chance pro Prüfung, 0..1</returns>
		internal static float Chance(float damagePercent, float speedKmh, bool exploded, Settings s)
		{
			float condition = 100f - damagePercent;
			float safeSpeed = Mathf.Max(s.baseSafeSpeed, condition);

			if (speedKmh <= safeSpeed)
				return 0f;

			float overSpeed = speedKmh - safeSpeed;
			float speedFactor = speedKmh * 0.1f;
			float tierMultiplier = 0.1f + Mathf.Floor(overSpeed / 10f) * 0.1f;
			float safeFactor = overSpeed * tierMultiplier;

			float damageFactor = damagePercent / 100f * Scale(s.damageScaling);
			if (exploded)
				damageFactor *= 2f;

			float chance = (speedFactor + safeFactor) * damageFactor;
			return Mathf.Clamp01(chance / 100f);
		}

		internal static float Scale(DamageScalingMode mode)
		{
			switch (mode)
			{
				case DamageScalingMode.Half: return 0.5f;
				case DamageScalingMode.High: return 1.5f;
				default: return 1f;
			}
		}
	}

	/// <summary>
	/// Entgleisungsrisiko beschädigter Fahrzeuge.
	/// GEÄNDERT: kein Postfix mehr auf Bogie.FixedUpdate (lief für jedes Drehgestell bei 50 Hz),
	/// sondern eine Prüfung aller Fahrzeuge im eingestellten Intervall. Nur Host/Einzelspieler –
	/// die Entgleisung selbst verteilt die Multiplayer-Mod.
	/// </summary>
	internal static class DerailRisk
	{
		private static readonly Dictionary<TrainCar, float> riskLevel = new Dictionary<TrainCar, float>();
		private static float timer;

		internal static void Tick(float elapsed)
		{
			var s = Main.Active;

			if (!s.enableDynamicDerailRisk || !Net.IsAuthority)
			{
				timer = 0f;
				return;
			}

			timer += elapsed;
			if (timer < s.derailInterval)
				return;

			timer = 0f;
			Cars.RemoveDestroyed(riskLevel);

			var cars = Cars.All;
			for (int i = 0; i < cars.Count; i++)
				Check(cars[i], s);
		}

		private static void Check(TrainCar car, Settings s)
		{
			if (car.derailed || car.rb == null || car.CarDamage == null)
				return;

			float speedKmh = Cars.SpeedKmh(car);
			float damage01 = car.CarDamage.DamagePercentage;
			float damagePercent = damage01 * 100f;

			if (speedKmh <= 1f || damagePercent <= 0f)
				return;

			bool exploded = damage01 >= 1f;
			float chance = DerailMath.Chance(damagePercent, speedKmh, exploded, s);

			riskLevel.TryGetValue(car, out float risk);

			if (chance > 0f && UnityEngine.Random.value < chance)
			{
				risk += s.riskIncreasePerHit;
				if (ModLog.RiskOn) ModLog.Risk($"HIT | Car={car.ID} | Risk={risk:F2} | Chance={chance * 100f:F1}% | Speed={speedKmh:F0} | Damage={damagePercent:F0}");
			}
			else
			{
				risk = Mathf.Max(0f, risk - s.riskDecreaseOnFail);
				if (chance > 0f && ModLog.RiskOn) ModLog.Risk($"MISS | Car={car.ID} | Risk={risk:F2} | Chance={chance * 100f:F1}%");
			}

			if (risk >= s.riskThreshold)
			{
				if (ModLog.RiskOn) ModLog.Risk($"DERAIL TRIGGERED | Car={car.ID} | Speed={speedKmh:F0}");

				risk = 0f;
				var bogie = car.FrontBogie;
				if (bogie != null)
					bogie.Derail("Dynamic derail system");
			}

			if (risk > 0f) riskLevel[car] = risk;
			else riskLevel.Remove(car);
		}

		internal static void Clear()
		{
			riskLevel.Clear();
			timer = 0f;
		}
	}
}
