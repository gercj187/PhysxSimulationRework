using System;
using System.Collections.Generic;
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
	/// Entgleiste Wagen erzeugen Schleif-/Aufprall-Staub auch auf Schotter (Gelände macht das Spiel selbst).
	/// GEÄNDERT: Feld- und Methodenzugriffe einmalig gecacht, Layer einmal ermittelt,
	/// Schotter-Erkennung pro Collider gemerkt (vorher pro Kollision Reflection und
	/// ein kompletter Transform-Pfad als String).
	/// </summary>
	[HarmonyPatch(typeof(DerailedParticles), "OnCollision")]
	internal static class DerailedParticlesFix
	{
		private static AccessTools.FieldRef<DerailedParticles, TrainCar>? carRef;
		private static Action<DerailedParticles, Collision>? doDrag;
		private static Action<DerailedParticles, Collision>? doImpact;

		private static int terrainLayer = -1;
		private static readonly Dictionary<int, bool> gravelCache = new Dictionary<int, bool>();

		[HarmonyPrepare]
		private static bool Prepare()
		{
			try
			{
				carRef = AccessTools.FieldRefAccess<DerailedParticles, TrainCar>("car");

				var drag = AccessTools.Method(typeof(DerailedParticles), "DoDrag", new[] { typeof(Collision) });
				var impact = AccessTools.Method(typeof(DerailedParticles), "DoImpact", new[] { typeof(Collision) });

				if (drag == null || impact == null)
				{
					ModLog.Error("DerailedParticles.DoDrag/DoImpact not found - terrain particles disabled");
					return false;
				}

				doDrag = AccessTools.MethodDelegate<Action<DerailedParticles, Collision>>(drag);
				doImpact = AccessTools.MethodDelegate<Action<DerailedParticles, Collision>>(impact);
				return true;
			}
			catch (Exception ex)
			{
				ModLog.Error($"DerailedParticles patch disabled: {ex.Message}");
				return false;
			}
		}

		private static void Prefix(DerailedParticles __instance, Collision collision, bool becausePause)
		{
			if (__instance == null || collision == null || becausePause)
				return;

			var car = carRef!(__instance);
			if (car == null || !car.derailed)
				return;

			var col = collision.collider;
			if (col == null)
				return;

			if (terrainLayer < 0)
				terrainLayer = LayerMask.NameToLayer("Terrain");

			// Gelände macht das Spiel selbst (danach läuft das Original). Hier NUR zusätzlich Schotter –
			// vorher wurde auf Gelände doppelt erzeugt: doppelt so viele halbtransparente Staubwolken
			// übereinander wirken fast schwarz statt hell wie im Original.
			if (col.gameObject.layer == terrainLayer || !IsGravel(col))
				return;

			doDrag!(__instance, collision);
			doImpact!(__instance, collision);
		}

		/// <summary>Gehört der Collider zum Schotterbett eines Gleises? (auch für die Krater)</summary>
		internal static bool IsGravelCollider(Collider col) => IsGravel(col);

		private static bool IsGravel(Collider col)
		{
			int id = col.GetInstanceID();

			if (gravelCache.TryGetValue(id, out bool gravel))
				return gravel;

			gravel = false;
			for (var t = col.transform; t != null; t = t.parent)
			{
				if (t.name.Contains("Near_Colliders_Gravel"))
				{
					gravel = true;
					break;
				}
			}

			if (gravelCache.Count > 4096)
				gravelCache.Clear();

			gravelCache[id] = gravel;
			return gravel;
		}
	}
}
