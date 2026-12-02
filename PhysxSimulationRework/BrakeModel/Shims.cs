// Ersatz für Teile, die das Bremsmodell nicht braucht: eigene UMM-Einstellungen, Bremsventilraster,
// G/P-Hebel, Caboose-Ventil, Angleichen-Taste, Vakuumbremse, Hinweis-Einblendungen, eigener Multiplayer-Teil.
#nullable disable
using System;
using DV.Simulation.Brake;
using PhysxSimulationRework.BrakeModel.Core;
using UnityModManagerNet;

namespace PhysxSimulationRework.BrakeModel
{
	/// <summary>Einstiegspunkt des übernommenen Modells – gesteuert von PhysxSimulationRework.</summary>
	public static class Main
	{
		public static UnityModManager.ModEntry Mod => PhysxSimulationRework.Main.Mod!;

		public static Settings Settings { get; } = new Settings();

		/// <summary>Ein Patch des Modells ließ sich nicht anwenden → Spiel-Bremse läuft.</summary>
		internal static bool Failed;

		private static bool otherChecked;
		private static bool otherActive;

		/// <summary>Die eigenständige Mod "Realistic Brakes" installiert und aktiv? Dann bleibt das eingebaute Bremsmodell aus.</summary>
		internal static bool OriginalModActive
		{
			get
			{
				if (!otherChecked)
				{
					otherChecked = true;
					var rb = UnityModManager.FindMod("RealisticBrakes");
					otherActive = rb != null && rb.Active;
					if (otherActive)
						PhysxSimulationRework.ModLog.Warn("Realistic Brakes is installed and active - the built-in brake model of PhysxSimulationRework stays off");
				}

				return otherActive;
			}
		}

		public static bool Active =>
			!Failed
			&& PhysxSimulationRework.Main.Enabled
			&& PhysxSimulationRework.Main.Active.enableAirBrakeSim
			&& PhysxSimulationRework.Net.IsAuthority
			&& !OriginalModActive;

		internal const string BuildFlavor = "psr";

		internal static void ReportOtherBrakeModsOnce() { }
	}

	public enum Equipment
	{
		European,
		American,
		Vacuum,
		Russian,
	}

	public enum LoadBraking
	{
		Period,
		EmptyLoad,
	}

	/// <summary>Feste Einstellungen: nur europäisch, keine G/P-Unterscheidung (alles P).</summary>
	public class Settings
	{
		public Equipment Equipment = Equipment.European;
		public float ChargingPressure = 5.0f;
		public bool EveryEngineUsesSetting = true;
		public bool DirectAdmission = true;
		public LoadBraking LoadBraking = LoadBraking.Period;
		public bool BrakeForceFromCar = true;
		public BrakingMode FreightMode = BrakingMode.Passenger;
		public bool ManualEmptyLoaded;

		public bool TractionCut => PhysxSimulationRework.Main.Active.enableTractionCut;
	}

	/// <summary>Kennzeichnung optionaler Patches (hier ohne Bedeutung).</summary>
	[AttributeUsage(AttributeTargets.Class)]
	internal sealed class OptionalPatchAttribute : Attribute { }

	/// <summary>Einblendungen → nur Log.</summary>
	internal static class Notice
	{
		public static void Show(string message, float seconds = 4f) => PhysxSimulationRework.ModLog.Info(message);
		public static void Warn(string message, float seconds = 4f) => PhysxSimulationRework.ModLog.Warn(message);
	}
}

namespace PhysxSimulationRework.BrakeModel.Sim
{
	/// <summary>Das Modell läuft nur beim Host/Einzelspieler; Clients übernehmen dessen Werte über PhysxSimulationRework.BrakeSync.</summary>
	internal static class Net
	{
		public static bool IsGuest => false;
		public static void Forget(BrakeSystem system) { }
		public static void ApplyPending(CarAir air) { }
	}
}

namespace PhysxSimulationRework.BrakeModel.Controls
{
	/// <summary>OHNE Bremsventilraster: der Hebel des Spiels wird stufenlos gelesen (immer "Travel").</summary>
	internal static class TrainBrakeHandle
	{
		public const byte LocalHand = 255;
		public static HandleZone ZoneOf(BrakeSystem system) => HandleZone.Travel;
		public static bool Stands(HandleZone zone, float stock) => true;
		public static void ClearZone(BrakeSystem system) { }
		public static bool Stays(HandleZone zone, BrakeSystem system) => false;
		public static void SetRemoteZone(TrainCar car, HandleZone zone, byte hand) { }
	}

	internal static class CabooseValve
	{
		public static bool AnyOpen => false;
		public static double TravelOf(TrainCar car) => 0.0;
	}

	internal static class AdjustKey
	{
		public static bool Held(TrainCar car) => false;
	}

	internal static class EjectorSound
	{
		public static void Attach(TrainCar car) { }
	}
}
