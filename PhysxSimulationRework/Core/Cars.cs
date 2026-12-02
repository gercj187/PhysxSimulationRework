using System;
using System.Collections.Generic;
using System.Reflection;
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
	/// Zentrale Wagenliste und gemeinsame Helfer.
	/// Ersetzt die vielen Patches, die pro Wagen und Physik-Tick liefen.
	/// </summary>
	internal static class Cars
	{
		private static readonly List<TrainCar> cache = new List<TrainCar>(512);
		private static float nextRefresh;
		private static int pruneFrame = -1;

		/// <summary>Alle Fahrzeuge, höchstens 1× pro Sekunde neu eingelesen.</summary>
		public static List<TrainCar> All
		{
			get
			{
				if (Time.unscaledTime >= nextRefresh)
					Refresh();
				else if (pruneFrame != Time.frameCount)
				{
					// gelöschte Wagen (Comms-Radio, Aufräumen) nicht bis zum nächsten Einlesen liefern
					pruneFrame = Time.frameCount;
					for (int i = cache.Count - 1; i >= 0; i--)
						if (cache[i] == null)
							cache.RemoveAt(i);
				}

				return cache;
			}
		}

		public static void Invalidate() => nextRefresh = 0f;

		private static void Refresh()
		{
			nextRefresh = Time.unscaledTime + 1f;
			cache.Clear();

			var spawner = CarSpawner.Instance;
			if (spawner == null)
				return;

			var all = spawner.AllCars;
			if (all == null)
				return;

			foreach (var car in all)
			{
				if (car != null)
					cache.Add(car);
			}
		}

		// -------------------------------------------------
		// Identität (gleich bei Host und Clients, bleibt über Speichern/Laden erhalten)
		// -------------------------------------------------
		public static string Key(TrainCar car)
		{
			string guid = car.CarGUID;
			return string.IsNullOrEmpty(guid) ? car.ID : guid;
		}

		public static float SpeedKmh(TrainCar car)
		{
			return car.rb != null ? car.rb.velocity.magnitude * 3.6f : 0f;
		}

		/// <summary>Kastenschaden 0..1 (1 = zerstört).</summary>
		public static float Damage01(TrainCar car)
		{
			return car.CarDamage != null ? car.CarDamage.DamagePercentage : 0f;
		}

		/// <summary>Gemeinsame Geschwindigkeitsstufen für Überhitzung und Radschleudern.</summary>
		public static float DamageSpeedMultiplier(float speedKmh)
		{
			if (speedKmh < 30f)
				return 1f;

			return Mathf.Min(2f, 1.10f + Mathf.Floor((speedKmh - 30f) / 10f) * 0.15f);
		}

		// -------------------------------------------------
		// Kupplungen
		// -------------------------------------------------
		public static bool IsChainAttached(ChainCouplerInteraction.State state)
		{
			return state == ChainCouplerInteraction.State.Attached_Loose
				|| state == ChainCouplerInteraction.State.Attached_Tight
				|| state == ChainCouplerInteraction.State.Attached_Tightening_Couple
				|| state == ChainCouplerInteraction.State.Attached_Loosening_Uncouple;
		}

		/// <summary>
		/// Liefert die Kupplung, deren Schraubenkupplung (Kette) im Haken des Nachbarn hängt.
		/// Die Gegenseite steht dabei im Zustand "Disabled". Null, wenn das Ketten-Skript
		/// (z. B. weit entfernt, nicht geladen) nicht verfügbar ist.
		/// </summary>
		public static Coupler? ChainOwner(Coupler coupler)
		{
			if (coupler == null)
				return null;

			var own = coupler.ChainScript;
			if (own != null && IsChainAttached(own.CurrentState))
				return coupler;

			var other = coupler.coupledTo;
			if (other != null)
			{
				var otherScript = other.ChainScript;
				if (otherScript != null && IsChainAttached(otherScript.CurrentState))
					return other;
			}

			return null;
		}

		/// <summary>Physischer Joint eines gekuppelten Paars (liegt an einer der beiden Kupplungen).</summary>
		public static ConfigurableJoint? PairJoint(Coupler coupler, out Coupler? jointOwner)
		{
			jointOwner = null;

			if (coupler == null)
				return null;

			if (coupler.rigidCJ != null)
			{
				jointOwner = coupler;
				return coupler.rigidCJ;
			}

			var other = coupler.coupledTo;
			if (other != null && other.rigidCJ != null)
			{
				jointOwner = other;
				return other.rigidCJ;
			}

			return null;
		}

		// -------------------------------------------------
		// Schaden
		// -------------------------------------------------
		/// <summary>
		/// Karosserieschaden in Zehntausendsteln der vollen Gesundheit (500 = 5 %).
		/// Früher ging der Wert roh an DamageCar(…, true): das rechnet mit der Schadensempfindlichkeit
		/// der Spieleinstellungen und mit absoluten Lebenspunkten → je nach Wagen/Einstellung
		/// kam praktisch nichts an. Jetzt: Anteil von maxHealth, ohne Empfindlichkeit.
		/// Wagen, bei denen das Spiel Schaden abgeschaltet hat (ignoreDamage), bleiben verschont.
		/// </summary>
		public static bool ApplyBodyDamage(TrainCar car, float amount)
		{
			if (car == null || amount <= 0f)
				return false;

			var damage = car.CarDamage;
			if (damage == null)
				return false;

			float before = damage.currentHealth;
			damage.DamageCar(damage.maxHealth * amount / 10000f, false);

			if (damage.currentHealth >= before - 1e-4f)
			{
				if (ModLog.CouplerOn || ModLog.WheelOn)
					ModLog.Info($"Body damage on {car.ID} had no effect (health {before:F0}/{damage.maxHealth:F0}, damage disabled for this car?)");
				return false;
			}

			return true;
		}

		// -------------------------------------------------
		// Aufräumen von Dictionaries mit zerstörten Unity-Objekten als Schlüssel
		// -------------------------------------------------
		private static readonly List<TrainCar> deadCars = new List<TrainCar>();

		public static void RemoveDestroyed<T>(Dictionary<TrainCar, T> dict)
		{
			deadCars.Clear();

			foreach (var key in dict.Keys)
			{
				if (key == null)
					deadCars.Add(key!);
			}

			for (int i = 0; i < deadCars.Count; i++)
				dict.Remove(deadCars[i]);
		}
	}
}
