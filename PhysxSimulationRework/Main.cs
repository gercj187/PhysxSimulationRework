using System;
using System.Reflection;
using HarmonyLib;
using UnityModManagerNet;

namespace PhysxSimulationRework
{
	public static class Main
	{
		public static UnityModManager.ModEntry? Mod;

		/// <summary>Lokal gespeicherte Einstellungen (Settings-Menü dieses Spielers).</summary>
		public static Settings Settings = new Settings();

		/// <summary>
		/// Wirksame Einstellungen. Im Multiplayer als Client die vom Host gesendeten,
		/// sonst die eigenen. Alle Features lesen ausschließlich hieraus.
		/// </summary>
		public static Settings Active => Net.HostSettings ?? Settings;

		public static bool Enabled { get; private set; }

		private static Harmony? harmony;

		/// <summary>Stand des Quellcodes – steht beim Laden in der Player.log (prüfen, ob die neue DLL läuft).</summary>
		internal const string BUILD = "2026-12-02 16:05";

		public static bool Load(UnityModManager.ModEntry modEntry)
		{
			Mod = modEntry;
			Settings = UnityModManager.ModSettings.Load<Settings>(modEntry) ?? new Settings();

			Loc.Init();

			modEntry.OnGUI = SettingsGui.Draw;
			modEntry.OnSaveGUI = OnSaveGUI;
			modEntry.OnToggle = OnToggle;

			Enable();
			Net.TryInit();

			ModLog.Info($"Mod loaded - source build {BUILD}");
			return true;
		}

		private static void OnSaveGUI(UnityModManager.ModEntry modEntry)
		{
			Settings.Save(modEntry);
		}

		private static bool OnToggle(UnityModManager.ModEntry modEntry, bool value)
		{
			if (value) Enable();
			else Disable();
			return true;
		}

		private static void Enable()
		{
			if (Enabled || Mod == null)
				return;

			harmony ??= new Harmony(Mod.Info.Id);

			// Genau EIN Patch-Durchlauf pro Aktivierung – aber je Klasse abgesichert:
			// ein Patch, der in dieser Spielversion nicht passt, darf nicht alle anderen mitreißen.
			PatchAllSafe(harmony);

			Runner.EnsureExists();
			Enabled = true;
		}

		private static void PatchAllSafe(Harmony h)
		{
			System.Type[] types;
			try { types = Assembly.GetExecutingAssembly().GetTypes(); }
			catch (ReflectionTypeLoadException e) { types = System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Where(e.Types, t => t != null)); }

			int failed = 0;
			foreach (var type in types)
			{
				if (type.GetCustomAttributes(typeof(HarmonyPatch), true).Length == 0)
					continue;

				try
				{
					h.CreateClassProcessor(type).Patch();
				}
				catch (System.Exception ex)
				{
					failed++;
					ModLog.Error($"Patch {type.FullName} failed: {ex.GetBaseException().Message}");

					// Bremsmodell nur ganz oder gar nicht
					if (type.Namespace != null && type.Namespace.StartsWith("PhysxSimulationRework.BrakeModel"))
						PhysxSimulationRework.BrakeModel.Main.Failed = true;
				}
			}

			if (PhysxSimulationRework.BrakeModel.Main.Failed)
				ModLog.Error("Built-in brake model disabled (a patch failed) - the game's own brake runs");

			if (failed == 0)
				ModLog.Info("All patches applied");
		}

		private static void Disable()
		{
			if (!Enabled || Mod == null)
				return;

			Enabled = false;

			try
			{
				CouplerStress.RestoreAll();
				BrokenChains.ShowAll();
				DamageEffects.RestoreAll();
				TurntableTweaks.RestoreAll();
				BufferShortening.RestoreAll();
				TightCouplingGap.RestoreAll();
				TightChainVisual.RestoreAll();
				CompressorStartDelay.RestoreAll();
				TurntableBeacon.RemoveAll();
				BrakeReleaseSecond.RemoveAll();
				BogieTearOff.Clear();
				BufferTearOff.Clear();
				DerailFriction.Clear();
				BrakeSync.Clear();
			}
			catch (Exception ex)
			{
				ModLog.Error($"Restore on disable failed: {ex}");
			}

			harmony?.UnpatchAll(Mod.Info.Id);
			Runner.DestroyInstance();
		}
	}
}
