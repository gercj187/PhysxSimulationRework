using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace PhysxSimulationRework
{
	/// <summary>
	/// Abgerissene Teile (Drehgestelle, Puffer): Das Original wird unsichtbar (forceRenderingOff – das Spiel
	/// schaltet es so nicht wieder ein), an genau seiner Stelle entsteht eine reine Optik-Kopie mit einfachem
	/// Kasten-Collider und eigener Physik. Sie bekommt nur die Geschwindigkeit des Wagens an diesem Punkt.
	/// Mit dem eigenen Wagen kollidiert sie erst nach einer Schonfrist (sie steckt anfangs darin).
	/// Die Kopien werden bei der Ursprungsverschiebung des Spiels (WorldMover) angemeldet, sonst blieben sie
	/// bei jeder Verschiebung stehen und lägen danach meterweit daneben oder in der Luft.
	/// Flugbahn und Liegeplatz rechnet jeder Rechner selbst.
	/// </summary>
	internal static class PartDebris
	{
		private const float OWN_CAR_GRACE = 1f;   // s

		internal sealed class Piece
		{
			public GameObject? go;
			public BoxCollider? box;
			public float collideWithCarAt;
			public bool collidesWithCar;
			public readonly List<Renderer> hidden = new List<Renderer>();
			public readonly List<Collider> carColliders = new List<Collider>();
		}

		private static readonly List<Renderer> rendererBuffer = new List<Renderer>();
		private static readonly HashSet<Renderer> lod0 = new HashSet<Renderer>();
		private static readonly HashSet<Renderer> lodOther = new HashSet<Renderer>();
		private static PhysicMaterial? material;

		/// <summary>
		/// Kopie von <paramref name="source"/> erzeugen und das Original ausblenden.
		/// <paramref name="layer"/> &lt; 0 = Standard-Ebene. null = nichts Sichtbares gefunden.
		/// </summary>
		internal static Piece? Spawn(TrainCar car, Transform source, string name, float mass, int layer, bool fly) =>
			Spawn(car, new[] { source }, name, mass, layer, fly);

		/// <summary>Mehrere Teile (z. B. Puffer + Pufferhülse) als EINE Kopie; Lage/Drehung vom ersten.</summary>
		internal static Piece? Spawn(TrainCar car, IList<Transform> sources, string name, float mass, int layer, bool fly)
		{
			var source = sources[0];
			// nur höchste Detailstufe kopieren, alle Stufen ausblenden
			lod0.Clear();
			lodOther.Clear();
			foreach (var src in sources)
			foreach (var group in src.GetComponentsInChildren<LODGroup>(true))
			{
				var lods = group.GetLODs();
				for (int l = 0; l < lods.Length; l++)
				{
					if (lods[l].renderers == null)
						continue;
					foreach (var r in lods[l].renderers)
						if (r != null)
							(l == 0 ? lod0 : lodOther).Add(r);
				}
			}

			rendererBuffer.Clear();
			foreach (var src in sources)
			{
				if (src == null)
					continue;
				foreach (var r in src.GetComponentsInChildren<Renderer>(true))
					if (!rendererBuffer.Contains(r))
						rendererBuffer.Add(r);
			}

			var root = new GameObject(name);
			root.transform.SetPositionAndRotation(source.position, source.rotation);
			RegisterWithWorld(root.transform);

			var piece = new Piece { go = root };
			var bounds = new Bounds();
			bool hasBounds = false;

			foreach (var r in rendererBuffer)
			{
				if (r == null || !r.enabled || r.forceRenderingOff || !r.gameObject.activeInHierarchy)
					continue;

				piece.hidden.Add(r);

				if (!(r is MeshRenderer mr) || (lodOther.Contains(r) && !lod0.Contains(r)))
					continue;

				var mf = r.GetComponent<MeshFilter>();
				if (mf == null || mf.sharedMesh == null)
					continue;

				var go = new GameObject(r.name);
				go.transform.SetParent(root.transform, false);
				go.transform.SetPositionAndRotation(r.transform.position, r.transform.rotation);
				go.transform.localScale = r.transform.lossyScale;
				go.AddComponent<MeshFilter>().sharedMesh = mf.sharedMesh;
				var copy = go.AddComponent<MeshRenderer>();
				copy.sharedMaterials = mr.sharedMaterials;
				copy.shadowCastingMode = mr.shadowCastingMode;
				copy.receiveShadows = mr.receiveShadows;

				var mb = mf.sharedMesh.bounds;
				for (int c = 0; c < 8; c++)
				{
					var corner = mb.center + Vector3.Scale(mb.extents, new Vector3((c & 1) == 0 ? -1 : 1, (c & 2) == 0 ? -1 : 1, (c & 4) == 0 ? -1 : 1));
					var local = root.transform.InverseTransformPoint(go.transform.TransformPoint(corner));
					if (!hasBounds) { bounds = new Bounds(local, Vector3.zero); hasBounds = true; }
					else bounds.Encapsulate(local);
				}
			}

			if (!hasBounds)
			{
				Destroy(piece);
				return null;
			}

			foreach (var r in piece.hidden)
				r.forceRenderingOff = true;

			var box = root.AddComponent<BoxCollider>();
			box.center = bounds.center;
			box.size = Vector3.Max(bounds.size * 0.9f, new Vector3(0.1f, 0.1f, 0.1f));
			material ??= new PhysicMaterial("PSR_PartDebris") { dynamicFriction = 0.7f, staticFriction = 0.9f, bounciness = 0.05f };
			box.sharedMaterial = material;
			piece.box = box;
			SetLayer(root.transform, layer >= 0 ? layer : GroundLayer(car));

			foreach (var c in car.GetComponentsInChildren<Collider>(true))
			{
				if (c == null)
					continue;
				piece.carColliders.Add(c);
				Physics.IgnoreCollision(box, c, true);
			}
			piece.collideWithCarAt = Time.time + OWN_CAR_GRACE;

			var body = root.AddComponent<Rigidbody>();
			body.mass = mass;
			body.drag = 0.05f;
			body.angularDrag = 0.3f;
			body.interpolation = RigidbodyInterpolation.Interpolate;
			body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
			body.maxDepenetrationVelocity = 2f;

			if (fly && car.rb != null)
			{
				body.velocity = car.rb.GetPointVelocity(source.position);
				body.angularVelocity = car.rb.angularVelocity;
			}

			return piece;
		}

		/// <summary>Regelmäßig: nach der Schonfrist mit dem eigenen Wagen kollidieren, Original bleibt unsichtbar.</summary>
		internal static void Maintain(Piece piece)
		{
			if (!piece.collidesWithCar && piece.box != null && Time.time >= piece.collideWithCarAt)
			{
				foreach (var c in piece.carColliders)
					if (c != null)
						Physics.IgnoreCollision(piece.box, c, false);
				piece.collidesWithCar = true;
				piece.carColliders.Clear();
			}

			foreach (var r in piece.hidden)
				if (r != null && !r.forceRenderingOff)
					r.forceRenderingOff = true;
		}

		/// <summary>Kopie weg, Original wieder sichtbar.</summary>
		internal static void Destroy(Piece? piece)
		{
			if (piece == null)
				return;

			if (piece.go != null)
			{
				UnregisterFromWorld(piece.go.transform);
				UnityEngine.Object.Destroy(piece.go);
				piece.go = null;
			}

			foreach (var r in piece.hidden)
				if (r != null)
					r.forceRenderingOff = false;
			piece.hidden.Clear();
		}

		/// <summary>
		/// Ebene, die sicher an Gelände und Wagen stößt: die der Entgleisungs-Collider ([colliders]/[bogies])
		/// des Wagens, sonst die seiner [collision]-Collider. Die Standard-Ebene stößt in Derail Valley
		/// nicht überall ans Gelände (Teile fielen durch den Boden).
		/// </summary>
		internal static int GroundLayer(TrainCar car)
		{
			BogieTearOff.FindColliderRoots(car, out var bogies, out var collision);
			foreach (var root in new[] { bogies, collision })
			{
				if (root == null)
					continue;
				foreach (var c in root.GetComponentsInChildren<Collider>(true))
					if (c != null && !c.isTrigger)
						return c.gameObject.layer;
			}
			return 0;
		}

		private static void SetLayer(Transform t, int layer)
		{
			t.gameObject.layer = layer;
			for (int i = 0; i < t.childCount; i++)
				SetLayer(t.GetChild(i), layer);
		}

		// -------------------------------------------------
		// Ursprungsverschiebung (WorldMover)
		// -------------------------------------------------
		private static bool moverLooked;
		private static System.Reflection.PropertyInfo? moverInstance;
		private static System.Reflection.MethodInfo? moverAdd;
		private static System.Reflection.FieldInfo? moverList;

		private static object? Mover()
		{
			if (!moverLooked)
			{
				moverLooked = true;
				try
				{
					var type = AccessTools.TypeByName("WorldMover");
					if (type == null)
					{
						ModLog.Warn("Part debris: WorldMover not found - debris is not moved with the world origin");
					}
					else
					{
						moverInstance = AccessTools.Property(type, "Instance");
						moverAdd = AccessTools.Method(type, "AddObjectToMove", new[] { typeof(Transform) });
						moverList = AccessTools.Field(type, "objectsToMove");
					}
				}
				catch (Exception ex)
				{
					ModLog.Warn($"Part debris: WorldMover lookup failed: {ex.Message}");
				}
			}

			try { return moverInstance?.GetValue(null, null); }
			catch { return null; }
		}

		private static void RegisterWithWorld(Transform t)
		{
			try
			{
				var mover = Mover();
				if (mover != null && moverAdd != null)
					moverAdd.Invoke(mover, new object[] { t });
			}
			catch (Exception ex)
			{
				ModLog.Warn($"Part debris: registering with WorldMover failed: {ex.Message}");
			}
		}

		private static void UnregisterFromWorld(Transform t)
		{
			try
			{
				var mover = Mover();
				if (mover != null && moverList?.GetValue(mover) is System.Collections.IList list)
					list.Remove(t);
			}
			catch { }
		}
	}
}
