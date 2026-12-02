using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using DV.Simulation.Brake;
using DV.ThingTypes;

namespace PhysxSimulationRework
{
	/// <summary>
	/// Zweiter Lösezug (Griff + Lagerbock + Zugstange) auf der anderen Wagenseite.
	///
	/// Vorbild Custom Car Loader: Der Lösezug ist ein fertiges Teil "BrakeCylinderRelease" im Prefab der
	/// Außen-Bedienteile (TrainCarLivery.externalInteractablesPrefab). CCL setzt es in eigene Prefabs ein.
	/// Die Prefabs des Spiels sind aber "persistent" – Unity lässt dort nichts einhängen (Build 12:45:
	/// "Cannot instantiate objects with a parent which is persistent", die Kopie landete lose in der Welt).
	///
	/// Darum: Sobald das Spiel die Außen-Bedienteile eines Wagens geladen hat (Postfix), wird das Teil aus
	/// dem unberührten PREFAB (nicht aus dem schon eingerichteten Wagen!) direkt mit Zielposition in die
	/// geladenen Bedienteile instanziert. Das Spiel richtet die Kopie dann genau wie das Original ein
	/// (Rigidbody, Joint, Greif-Fläche, Feeder). Position: 180° um die senkrechte Achse durch die Wagenmitte an derselben Längsstelle (beide Züge am selben Löseventil).
	///
	/// Gilt für alle Fahrzeuge mit genau EINEM Lösezug, auch CCL-Wagen. Gemoddete Wagen, die schon zwei
	/// (oder mehr) haben, bleiben unverändert. Immer aktiv (keine Einstellung mehr).
	/// </summary>
	internal static class BrakeReleaseSecond
	{
		internal const string SUFFIX = " (PSR 2nd side)";

		private static readonly List<GameObject> added = new List<GameObject>();
		private static readonly HashSet<string> logged = new HashSet<string>();

		internal static void OnLoaded(TrainCar car)
		{
			try
			{
				if (!Main.Enabled || car == null || car.carLivery == null)
					return;

				var instance = car.loadedExternalInteractables;
				if (instance == null)
					return;

				var livery = car.carLivery;
				var prefab = livery.externalInteractablesPrefab;
				var exploded = livery.explodedExternalInteractablesPrefab;
				if (exploded != null && instance.name.StartsWith(exploded.name) && (prefab == null || !instance.name.StartsWith(prefab.name + "(")))
					prefab = exploded;
				if (prefab == null)
					return;

				Add(car, prefab, instance, CenterZ(livery));
			}
			catch (System.Exception ex)
			{
				ModLog.Error($"Second brake release failed: {ex}");
			}
		}

		private static void Add(TrainCar car, GameObject prefab, GameObject instance, float centerZ)
		{
			string liveryId = car.carLivery.id;
			var root = prefab.transform;
			var instRoot = instance.transform;

			// schon da?
			for (int i = 0; i < instRoot.childCount; i++)
				if (instRoot.GetChild(i).name.EndsWith(SUFFIX))
					return;

			// Nur Fahrzeuge mit genau EINEM Lösezug. Gemoddete Wagen mit schon zwei (oder mehr) bleiben unverändert.
			// Gezählt wird im Prefab UND in den geladenen Bedienteilen (CCL kann Teile erst beim Laden erzeugen),
			// jeweils nach Feedern und nach Lösezug-Teilen mit Namen.
			var feeders = prefab.GetComponentsInChildren<BrakeCylinderReleaseButtonFeeder>(true);
			int count = Mathf.Max(
				Mathf.Max(feeders.Length, CountFeeders(instRoot)),
				Mathf.Max(CountNamedUnits(root), CountNamedUnits(instRoot)));
			if (feeders.Length != 1 || count != 1)
			{
				if (logged.Add(liveryId))
					ModLog.Info($"Second brake release: {liveryId} has {count} brake release handles - left as it is");
				return;
			}

			var unit = FindUnit(feeders[0].transform, root);
			string relParent = unit.parent == root ? "" : RelPath(unit.parent, root);
			var instParent = relParent.Length == 0 ? instRoot : instRoot.Find(relParent);
			if (instParent == null)
			{
				if (logged.Add(liveryId))
					ModLog.Warn($"Second brake release: '{relParent}' not found in the loaded parts of {liveryId}");
				return;
			}

			// Lage im Koordinatensystem der Bedienteile-Wurzel (= Wagen), aus dem unberührten Prefab
			Vector3 posR = root.InverseTransformPoint(unit.position);
			Quaternion rotR = Quaternion.Inverse(root.rotation) * unit.rotation;
			var turn = Quaternion.Euler(0f, 180f, 0f);
			// Beide Lösezüge hängen am selben Löseventil: gleiche Höhe und gleiche Stelle in Längsrichtung,
			// nur auf der anderen Seite → 180° um die senkrechte Achse durch die Wagenmitte (x = 0) an dieser Stelle
			// Ausnahme Atommüllwagen (NuclearFlask): Lösezug an der Stirnseite, daneben die Handbremse →
			// diagonal an die andere Ecke (Drehung um die Wagenmitte)
			bool diagonal = liveryId.IndexOf("NuclearFlask", System.StringComparison.OrdinalIgnoreCase) >= 0;
			var center = new Vector3(0f, posR.y, diagonal ? centerZ : posR.z);
			Vector3 newPosR = center + turn * (posR - center);
			Quaternion newRotR = turn * rotR;

			var clone = Object.Instantiate(unit.gameObject, instRoot.TransformPoint(newPosR), instRoot.rotation * newRotR, instParent);
			clone.name = unit.name + SUFFIX;
			added.Add(clone);

			if (logged.Add(liveryId))
				ModLog.Info($"Second brake release added on {liveryId} ('{RelPath(unit, root)}' x={posR.x:F2} z={posR.z:F2} → x={newPosR.x:F2} z={newPosR.z:F2}, car centre z={centerZ:F2})");
		}

		/// <summary>
		/// Das ganze Lösezug-Teil (Griff, Bock, Stange): Vorfahre namens "BrakeCylinderRelease"/"[brake release]",
		/// sonst der größte Vorfahre unter der Wurzel, in dem kein anderes Bedienelement steckt.
		/// </summary>
		private static Transform FindUnit(Transform feeder, Transform root)
		{
			for (var a = feeder; a != null && a != root; a = a.parent)
			{
				if (a.name.StartsWith("BrakeCylinderRelease") || a.name.StartsWith("[brake release]"))
					return a;
			}

			var best = feeder;
			for (var a = feeder.parent; a != null && a != root; a = a.parent)
			{
				if (CountControlSpecs(a) > 1)
					break;
				best = a;
			}
			return best;
		}

		private static int CountFeeders(Transform root)
		{
			int n = 0;
			foreach (var f in root.GetComponentsInChildren<BrakeCylinderReleaseButtonFeeder>(true))
				if (!IsOurs(f.transform, root))
					n++;
			return n;
		}

		/// <summary>Lösezug-Teile nach Namen (äußerstes zählt, eigene Kopien nicht).</summary>
		private static int CountNamedUnits(Transform root)
		{
			int n = 0;
			foreach (var t in root.GetComponentsInChildren<Transform>(true))
			{
				if (t == root || !IsReleaseName(t.name) || IsOurs(t, root))
					continue;
				bool nested = false;
				for (var a = t.parent; a != null && a != root; a = a.parent)
					if (IsReleaseName(a.name)) { nested = true; break; }
				if (!nested)
					n++;
			}
			return n;
		}

		// genau "BrakeCylinderRelease" (auch "… (1)", "…(Clone)") oder "[brake release]" – keine Teile wie "BrakeCylinderReleaseHandle"
		private static readonly System.Text.RegularExpressions.Regex ReleaseName = new System.Text.RegularExpressions.Regex(
			@"^(BrakeCylinderRelease|\[brake release\])\s*(\(\d+\)|\(Clone\)|\d+)?$",
			System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

		private static bool IsReleaseName(string name) => ReleaseName.IsMatch(name);

		private static bool IsOurs(Transform t, Transform root)
		{
			for (var a = t; a != null && a != root; a = a.parent)
				if (a.name.EndsWith(SUFFIX))
					return true;
			return false;
		}

		private static int CountControlSpecs(Transform t)
		{
			int n = 0;
			foreach (var mb in t.GetComponentsInChildren<MonoBehaviour>(true))
			{
				if (mb == null) continue;
				for (var tp = mb.GetType(); tp != null && tp != typeof(MonoBehaviour); tp = tp.BaseType)
				{
					if (tp.Name == "ControlSpec" || tp.Name == "ControlImplBase") { n++; break; }
				}
			}
			return n;
		}

		private static string RelPath(Transform t, Transform root)
		{
			var s = t.name;
			for (var a = t.parent; a != null && a != root; a = a.parent)
				s = a.name + "/" + s;
			return s;
		}

		/// <summary>Wagenmitte (z) im Wagen-Prefab: Mitte zwischen den Drehgestellen.</summary>
		private static float CenterZ(TrainCarLivery livery)
		{
			var prefab = livery.prefab;
			if (prefab == null)
				return 0f;

			var bogies = prefab.GetComponentsInChildren<Bogie>(true);
			if (bogies.Length < 2)
				return 0f;

			float min = float.MaxValue, max = float.MinValue;
			foreach (var b in bogies)
			{
				float z = prefab.transform.InverseTransformPoint(b.transform.position).z;
				min = Mathf.Min(min, z);
				max = Mathf.Max(max, z);
			}
			return (min + max) * 0.5f;
		}

		/// <summary>Mod aus: Kopien entfernen.</summary>
		internal static void RemoveAll()
		{
			foreach (var go in added)
				if (go != null)
					Object.Destroy(go);
			added.Clear();
		}

		internal static void Clear()
		{
			added.Clear();
		}
	}

	[HarmonyPatch(typeof(TrainCar), "LoadExternalInteractables")]
	internal static class TrainCar_LoadExternalInteractables_Patch
	{
		[HarmonyPostfix]
		private static void Postfix(TrainCar __instance) => BrakeReleaseSecond.OnLoaded(__instance);
	}
}
