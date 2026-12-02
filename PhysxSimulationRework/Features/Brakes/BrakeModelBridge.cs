using UnityEngine;

namespace PhysxSimulationRework
{
	/// <summary>
	/// Verbindung zwischen den Einstellungen von PhysxSimulationRework und dem eingebauten
	/// Bremsmodell (Ordner BrakeModel, Herkunft siehe THIRD-PARTY-NOTICES.txt).
	/// </summary>
	internal static class BrakeModelBridge
	{
		/// <summary>
		/// Das Modell (eingebaut oder das echte Realistic Brakes) entlüftet ein offenes Schlauchende
		/// gegen einen geschlossenen Hahn selbst – dann bleibt der Entlüftungs-Patch dieser Mod aus.
		/// </summary>
		internal static bool ModelHandlesVenting => PhysxSimulationRework.BrakeModel.Main.Active || PhysxSimulationRework.BrakeModel.Main.OriginalModActive;

		/// <summary>Runner, alle 0,2 s: Grenzwerte der Traktionssperre übernehmen.</summary>
		internal static void Tick()
		{
			var s = Main.Active;
			float cut = Mathf.Clamp(s.tractionCutBelowBar, 1f, 4.8f);
			PhysxSimulationRework.BrakeModel.Core.TractionCut.PipeCutBelow = cut * PhysxSimulationRework.BrakeModel.Core.Air.Bar;
			PhysxSimulationRework.BrakeModel.Core.TractionCut.RecoveredAbove = (cut + 0.5f) * PhysxSimulationRework.BrakeModel.Core.Air.Bar;
		}
	}
}
