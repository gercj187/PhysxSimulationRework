using System;
using System.Collections.Generic;
using System.Reflection;
using DV.Simulation.Brake;
using DV.Simulation.Controllers;
using HarmonyLib;
using UnityEngine;

namespace PhysxSimulationRework
{
	/// <summary>
	/// Der Kompressor einer Lok (nicht Dampf) springt erst an, wenn der Motor 5 s wirklich läuft –
	/// bei elektrischen Kompressoren (Akku-/Elektroloks, Hybride) 5 s nach dem Einschalten der Stromversorgung.
	///
	/// Bisher lief er sofort beim Anlassen mit. Das Spiel schaltet den Kompressor über das Signal
	/// CompressorSimController.OnCompressorActivationSignalChanged (Druckregler) in die Simulation und
	/// meldet dessen Förderleistung über OnProductionRateChanged an die Bremsanlage zurück.
	/// Solange Motor bzw. Strom nicht seit 5 s an sind, wird das Signal auf „aus“ gehalten und die
	/// Förderleistung auf 0 gesetzt – dann läuft der Kompressor weder hörbar noch füllt er.
	/// Dampfloks und unbekannte Bauarten bleiben unverändert.
	/// </summary>
	internal static class CompressorStartDelay
	{
		internal const float DELAY_SECONDS = 5f;

		private sealed class Info
		{
			public TrainCar car = null!;
			public CompressorSimController controller = null!;
			/// <summary>true = Motor läuft bzw. Strom ist an; null = keine Sperre.</summary>
			public Func<bool>? powered;
			public float onSince = -1f;
			public bool blocked;
		}

		private static readonly Dictionary<CompressorSimController, Info> infos = new Dictionary<CompressorSimController, Info>();
		private static readonly List<CompressorSimController> dead = new List<CompressorSimController>();
		private static readonly MethodInfo? signalChanged = AccessTools.Method(typeof(CompressorSimController), "OnCompressorActivationSignalChanged");
		private static readonly MethodInfo? rateChanged = AccessTools.Method(typeof(CompressorSimController), "OnProductionRateChanged");
		private static readonly FieldInfo? ratePortField = AccessTools.Field(typeof(CompressorSimController), "productionRateOutPort");
		private static PropertyInfo? portValueProp;
		private static readonly AccessTools.FieldRef<CompressorSimController, BrakeSystem>? brakeSystemRef =
			AccessTools.FieldRefAccess<CompressorSimController, BrakeSystem>("brakeSystem");

		internal static bool IsBlocked(CompressorSimController c)
		{
			if (c == null || !Main.Enabled)
				return false;
			var info = Get(c);
			return info != null && info.blocked;
		}

		private static Info? Get(CompressorSimController c)
		{
			if (infos.TryGetValue(c, out var info))
				return info;

			var car = TrainCar.Resolve(c.gameObject);
			if (car == null)
				return null;

			Func<bool>? powered = null;
			if (!PhysxSimulationRework.BrakeModel.Sim.CarAir.IsSteam(car))
				powered = PowerSource(car);

			info = new Info { car = car, controller = c, powered = powered };
			info.blocked = powered != null && !SafeOn(powered);
			infos[c] = info;
			return info;
		}

		/// <summary>
		/// Woran erkennt man, dass der Kompressor laufen DARF (Uhr der 5 s)?
		///  • vom Motor angetrieben (mechanischer Kompressor / Kompressor am Dieselmotor): Motor läuft
		///  • elektrisch (Akku-/Elektroloks, Diesel-Akku-Hybride wie die HX895): Stromversorgung eingeschaltet
		///    (Sicherung des Kompressors an, Spannung vorhanden) – unabhängig davon, ob der Diesel läuft
		/// null = keine Sperre (Dampf, unbekannte Bauart).
		/// </summary>
		private static Func<bool>? PowerSource(TrainCar car)
		{
			try
			{
				var flow = car.SimController != null ? car.SimController.SimulationFlow : null;
				if (flow == null || flow.OrderedSimComps == null)
					return null;

				bool engineDriven = false;
				foreach (var comp in flow.OrderedSimComps)
				{
					if (comp is LocoSim.Implementations.ElectricCompressor ec)
						return ElectricPowered(ec.powerFuseRef, ec.voltageNormalizedReader);
					if (comp is LocoSim.Implementations.Compressor gc)
						return ElectricPowered(gc.powerFuseRef, null);
					if (comp is LocoSim.Implementations.MechanicalCompressor || comp is LocoSim.Implementations.CompressorDieselEngine)
						engineDriven = true;
				}

				if (engineDriven)
				{
					var engine = car.GetComponentInChildren<EngineOnReader>(true);
					if (engine != null)
						return () => engine != null && engine.IsOn;
				}

				if (ModLog.BrakepipeOn)
					ModLog.Brakepipe($"Compressor start delay: {car.ID} - compressor type not recognised, not delayed");
				return null;
			}
			catch
			{
				return null;
			}
		}

		private static Func<bool>? ElectricPowered(LocoSim.Implementations.FuseReference? fuse, LocoSim.Implementations.PortReference? voltage)
		{
			if (fuse == null && voltage == null)
				return null;
			return () =>
			{
				if (fuse != null && !fuse.State)
					return false;
				if (voltage != null && voltage.IsConnected && voltage.Value < 0.05f)
					return false;   // Akku leer
				return true;
			};
		}

		private static bool SafeOn(Func<bool> f)
		{
			try { return f(); }
			catch { return true; }   // im Zweifel nicht sperren
		}

		/// <summary>Runner, alle 0,25 s.</summary>
		internal static void Tick()
		{
			float now = Time.time;
			dead.Clear();
			foreach (var pair in infos)
			{
				var info = pair.Value;
				if (pair.Key == null || info.car == null)
				{
					dead.Add(pair.Key!);
					continue;
				}
				if (info.powered == null)
					continue;

				bool on = SafeOn(info.powered);
				if (!on)
					info.onSince = -1f;
				else if (info.onSince < 0f)
					info.onSince = now;

				bool blocked = !on || now - info.onSince < DELAY_SECONDS;
				if (blocked == info.blocked)
					continue;

				info.blocked = blocked;
				Push(info);
				if (!blocked && ModLog.BrakepipeOn)
					ModLog.Brakepipe($"Compressor on {info.car.ID} released after {DELAY_SECONDS:0} s with engine running / power on");
			}
			for (int i = 0; i < dead.Count; i++)
				infos.Remove(dead[i]);
		}

		/// <summary>Den echten (oder gesperrten) Zustand ans Spiel geben.</summary>
		private static void Push(Info info)
		{
			try
			{
				var bs = brakeSystemRef != null ? brakeSystemRef(info.controller) : info.car.brakeSystem;
				if (bs == null || signalChanged == null)
					return;
				signalChanged.Invoke(info.controller, new object[] { bs.compressorActivationSignal });   // Prefix sperrt bei Bedarf
				if (info.blocked)
					bs.compressorProductionRate = 0f;
				else if (rateChanged != null && ratePortField != null)
				{
					// die Simulation meldet die Förderleistung nur bei Änderung → aktuellen Wert nachreichen
					var port = ratePortField.GetValue(info.controller);
					if (port != null)
					{
						portValueProp ??= port.GetType().GetProperty("Value");
						if (portValueProp?.GetValue(port) is float rate)
							rateChanged.Invoke(info.controller, new object[] { rate });
					}
				}
			}
			catch (Exception ex)
			{
				ModLog.Warn($"Compressor start delay on {info.car?.ID}: {ex.Message}");
			}
		}

		internal static void RestoreAll()
		{
			foreach (var info in infos.Values)
			{
				if (info.controller == null || !info.blocked)
					continue;
				info.blocked = false;
				Push(info);
			}
			infos.Clear();
		}

		internal static void Clear() => infos.Clear();
	}

	[HarmonyPatch(typeof(CompressorSimController), "OnCompressorActivationSignalChanged")]
	internal static class CompressorSimController_Signal_Patch
	{
		[HarmonyPrefix]
		private static void Prefix(CompressorSimController __instance, ref bool __0)
		{
			if (__0 && CompressorStartDelay.IsBlocked(__instance))
				__0 = false;
		}
	}

	[HarmonyPatch(typeof(CompressorSimController), "OnProductionRateChanged")]
	internal static class CompressorSimController_Rate_Patch
	{
		[HarmonyPrefix]
		private static void Prefix(CompressorSimController __instance, ref float __0)
		{
			if (__0 > 0f && CompressorStartDelay.IsBlocked(__instance))
				__0 = 0f;
		}
	}
}
