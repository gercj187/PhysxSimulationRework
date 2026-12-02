using System;
using HarmonyLib;
using Newtonsoft.Json.Linq;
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
	/// Eigener Bereich im Spielstand (Schlüssel "PhysxSimulationRework").
	/// Vanilla ignoriert unbekannte Schlüssel → der Spielstand bleibt auch ohne Mod ladbar.
	/// Zugriff auf SaveGameData per Reflection, weil GetJsonObject/GetJObject je nach
	/// Spielversion Instanz- oder Erweiterungsmethoden sind.
	/// </summary>
	internal static class SaveData
	{
		internal const string RootKey = "PhysxSimulationRework";

		private static Func<object, JObject?>? getRoot;
		private static bool resolveAttempted;

		private static object? GetSaveGameData()
		{
			var sgm = SaveGameManager.Instance;
			return sgm != null ? (object?)sgm.data : null;
		}

		private static JObject? GetRootJson()
		{
			var data = GetSaveGameData();
			if (data == null)
				return null;

			if (!resolveAttempted)
			{
				resolveAttempted = true;

				var m = AccessTools.Method(data.GetType(), "GetJsonObject");

				if (m != null)
					getRoot = d => m.Invoke(d, null) as JObject;
				else
					ModLog.Error("SaveGameData.GetJsonObject not found - broken chains will not be saved");
			}

			try { return getRoot?.Invoke(data); }
			catch (Exception ex)
			{
				ModLog.Error($"Reading save data failed: {ex}");
				return null;
			}
		}

		/// <summary>Eigener Bereich des Spielstands (beim Laden).</summary>
		public static JObject? Read()
		{
			return GetRootJson()?[RootKey] as JObject;
		}

		/// <summary>Wird kurz vor jedem Speichern aufgerufen.</summary>
		private static void Write()
		{
			if (!Net.IsAuthority)
				return;

			var root = GetRootJson();
			if (root == null)
				return;

			var mine = new JObject();
			BrokenChains.WriteSave(mine);
			root[RootKey] = mine;
		}

		/// <summary>
		/// UpdateInternalData ist in der normalen (nicht "publicized") Assembly-CSharp nicht
		/// öffentlich → per Namen suchen. Fehlt die Methode, wird nur dieser Patch übersprungen.
		/// </summary>
		[HarmonyPatch]
		private static class SaveGameManager_UpdateInternalData_Patch
		{
			private static System.Reflection.MethodBase? target;

			[HarmonyPrepare]
			private static bool Prepare()
			{
				target = AccessTools.Method(typeof(SaveGameManager), "UpdateInternalData");

				if (target == null)
					ModLog.Error("SaveGameManager.UpdateInternalData not found - broken chains will not be saved");

				return target != null;
			}

			[HarmonyTargetMethod]
			private static System.Reflection.MethodBase TargetMethod() => target!;

			private static void Postfix()
			{
				try { Write(); }
				catch (Exception ex) { ModLog.Error($"Writing save data failed: {ex}"); }
			}
		}
	}
}
