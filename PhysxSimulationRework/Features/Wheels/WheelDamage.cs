using System;
using System.Collections.Generic;
using System.Linq.Expressions;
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
	/// Schaden durch überhitzte Bremsen und blockierte Räder.
	///
	/// GEÄNDERT:
	/// • keine MonoBehaviours pro Wagen mehr (liefen jedes Frame mit Reflection),
	///   sondern 2× pro Sekunde eine Schleife über alle Fahrzeuge
	/// • Temperatur über einmal kompilierte Zugriffe statt FieldInfo.GetValue
	/// • BUGFIX: der Überhitzungs-Multiplikator gilt jetzt für alle Temperaturstufen
	///   (vorher nur unter 650 °C, darüber wurde er überschrieben)
	/// • Ein-/Ausschalten wirkt sofort, nicht erst nach Neuladen der Wagen
	/// • nur Host/Einzelspieler (den Wagenzustand verteilt die Multiplayer-Mod)
	/// </summary>
	internal static class WheelDamage
	{
		private const float OVERHEAT_MIN_TEMP = 600f;
		private const float OVERHEAT_INTERVAL = 30f;
		private const float SLIDE_THRESHOLD = 0.05f;
		private const float SLIDE_MIN_SPEED = 5f;
		private const float SLIDE_INTERVAL = 5f;
		private const float SLIDE_BASE_DAMAGE = 50f;

		private sealed class State
		{
			public float overheatTimer;
			public float slideTimer;
			public object? heatController;
			public bool heatResolved;
		}

		private static readonly Dictionary<TrainCar, State> states = new Dictionary<TrainCar, State>();

		// Zugriff auf brakeSystem.heatController.temperature – einmal pro Typ aufgebaut
		private static FieldInfo? heatControllerField;
		private static bool heatControllerResolved;
		private static readonly Dictionary<Type, Func<object, float>?> temperatureGetters = new Dictionary<Type, Func<object, float>?>();

		internal static void Tick(float elapsed)
		{
			var s = Main.Active;

			if (!s.enableWheelDamage || !Net.IsAuthority)
			{
				if (states.Count > 0)
					states.Clear();

				return;
			}

			bool overheat = s.enableBrakeOverheatDamage;
			bool slide = s.enableWheelslideDamage;

			if (!overheat && !slide)
				return;

			Cars.RemoveDestroyed(states);

			var cars = Cars.All;
			for (int i = 0; i < cars.Count; i++)
			{
				var car = cars[i];
				if (car.CarDamage == null || car.derailed)
					continue;

				if (!states.TryGetValue(car, out var st))
				{
					st = new State();
					states[car] = st;
				}

				float speed = Cars.SpeedKmh(car);

				if (overheat) TickOverheat(car, st, s, speed, elapsed);
				else st.overheatTimer = 0f;

				if (slide) TickSlide(car, st, s, speed, elapsed);
				else st.slideTimer = 0f;
			}
		}

		// -------------------------------------------------
		// Überhitzung
		// -------------------------------------------------
		private static void TickOverheat(TrainCar car, State st, Settings s, float speedKmh, float elapsed)
		{
			if (!TryGetTemperature(car, st, out float temp) || temp < OVERHEAT_MIN_TEMP)
			{
				st.overheatTimer = 0f;
				return;
			}

			st.overheatTimer += elapsed;
			if (st.overheatTimer < OVERHEAT_INTERVAL)
				return;

			st.overheatTimer = 0f;

			float mult = Cars.DamageSpeedMultiplier(speedKmh);
			float damage = OverheatTierDamage(temp) * s.overheatBaseDamage * mult;

			if (damage <= 0f)
				return;

			if (Cars.ApplyBodyDamage(car, damage) && ModLog.WheelOn)
				ModLog.Wheel($"OVERHEAT DAMAGE | Car={car.ID} | Temp={temp:F0} | Speed={speedKmh:F0} km/h | x{mult:F2} | {damage / 10000f:P2}");
		}

		internal static float OverheatTierDamage(float temp)
		{
			if (temp >= 999f) return 20f;
			if (temp >= 900f) return 15f;
			if (temp >= 850f) return 10f;
			if (temp >= 800f) return 5f;
			if (temp >= 750f) return 4f;
			if (temp >= 700f) return 3f;
			if (temp >= 650f) return 2f;
			return 1f;
		}

		private static bool TryGetTemperature(TrainCar car, State st, out float temp)
		{
			temp = 0f;

			if (!st.heatResolved)
			{
				st.heatResolved = true;
				st.heatController = ResolveHeatController(car);
			}

			var hc = st.heatController;
			if (hc == null)
				return false;

			var type = hc.GetType();
			if (!temperatureGetters.TryGetValue(type, out var getter))
			{
				getter = BuildFloatGetter(type, "temperature");
				temperatureGetters[type] = getter;

				if (getter == null)
					ModLog.Error($"{type.Name}.temperature not found - overheat damage disabled");
			}

			if (getter == null)
				return false;

			temp = getter(hc);
			return true;
		}

		private static object? ResolveHeatController(TrainCar car)
		{
			var bs = car.brakeSystem;
			if (bs == null)
				return null;

			if (!heatControllerResolved)
			{
				heatControllerResolved = true;
				heatControllerField = AccessTools.Field(bs.GetType(), "heatController");

				if (heatControllerField == null)
					ModLog.Error("BrakeSystem.heatController not found - overheat damage disabled");
			}

			return heatControllerField?.GetValue(bs);
		}

		private static Func<object, float>? BuildFloatGetter(Type type, string name)
		{
			MemberInfo? member = (MemberInfo?)AccessTools.Field(type, name) ?? AccessTools.Property(type, name);
			if (member == null)
				return null;

			try
			{
				var p = Expression.Parameter(typeof(object), "o");
				Expression access = Expression.MakeMemberAccess(Expression.Convert(p, type), member);
				if (access.Type != typeof(float))
					access = Expression.Convert(access, typeof(float));

				return Expression.Lambda<Func<object, float>>(access, p).Compile();
			}
			catch
			{
				return null;
			}
		}

		// -------------------------------------------------
		// Radschleudern / blockierte Räder
		// -------------------------------------------------
		private static void TickSlide(TrainCar car, State st, Settings s, float speedKmh, float elapsed)
		{
			var adhesion = car.adhesionController;

			if (adhesion == null || adhesion.wheelSlide <= SLIDE_THRESHOLD || speedKmh < SLIDE_MIN_SPEED)
			{
				st.slideTimer = 0f;
				return;
			}

			st.slideTimer += elapsed;
			if (st.slideTimer < SLIDE_INTERVAL)
				return;

			st.slideTimer = 0f;

			float mult = Cars.DamageSpeedMultiplier(speedKmh);
			float damage = SLIDE_BASE_DAMAGE * s.wheelslideBaseDamage * mult;

			if (damage <= 0f)
				return;

			if (Cars.ApplyBodyDamage(car, damage) && ModLog.WheelOn)
				ModLog.Wheel($"SLIDE DAMAGE | Car={car.ID} | Slide={adhesion.wheelSlide:F2} | x{mult:F2} | {damage / 10000f:P2}");
		}

		internal static void Clear()
		{
			states.Clear();
		}
	}
}
