using System;
using HarmonyLib;
using UnityEngine;
using DV;
using DV.Simulation.Cars;

namespace PhysxSimulationRework
{
	/// <summary>
	/// Staub beim Rutschen entgleister Wagen: Das Spiel liest im Stoß-Ereignis die Rigidbody-Daten der
	/// beteiligten Collider. Ist ein Collider in diesem Moment abgeschaltet (z. B. der Entgleisungs-Collider
	/// am Ende mit abgerissenem Drehgestell), liefert Unity keinen Rigidbody → NullReferenceException.
	/// Dann gibt es für diesen einen Stoß einfach keinen Staub.
	/// </summary>
	[HarmonyPatch]
	internal static class DerailedParticles_NullGuard_Patch
	{
		private static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
		{
			foreach (var name in new[] { "DoDrag", "DoImpact" })
			{
				var m = AccessTools.Method(typeof(DerailedParticles), name, new[] { typeof(Collision) });
				if (m != null)
					yield return m;
			}
		}

		private static Exception? Finalizer(Exception? __exception) =>
			__exception is NullReferenceException ? null : __exception;
	}

	/// <summary>
	/// Fehler des Spiels nach großen Unfällen: Ein Wagen ohne Logik-Teil (logicCar, schon halb gelöscht)
	/// landet in der Lösch-Liste (z. B. beim Schnellreisen) → NullReferenceException in
	/// PrepareTrainCarForDeleting, die Schnellreise bricht ab. Solche Wagen werden übersprungen.
	/// </summary>
	[HarmonyPatch(typeof(CarSpawner), nameof(CarSpawner.DeleteCar))]
	internal static class CarSpawner_DeleteCar_Guard_Patch
	{
		private static bool Prefix(TrainCar trainCar)
		{
			if (trainCar == null || trainCar.logicCar != null)
				return true;

			ModLog.Warn($"Skipped deleting '{trainCar.name}' ({trainCar.carLivery?.id}) - it has no logic car anymore (game bug after accidents)");
			return false;
		}
	}
}
