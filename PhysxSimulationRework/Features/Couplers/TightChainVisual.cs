using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace PhysxSimulationRework
{
	/// <summary>
	/// Optik der fest gedrehten Schraubenkupplung passend zur kürzeren Kupplung.
	///
	/// So zeichnet das Spiel die Kette: Sie ist eine IK-Kette (CCDIK) vom eigenen Zughaken zum
	/// Haken des Nachbarn. Die Länge der Spindel zwischen den beiden Muttern stellt HackIK ein:
	/// lose = minMaxLength.y (Standard 40 cm), fest = minMaxLength.x (Standard 10 cm). Ist der
	/// Abstand der Haken kürzer als Kette + Spindel, hängt die Kette durch.
	///
	/// Mit verkürzten Puffern macht <see cref="TightCouplingGap"/> die feste Kupplung um die
	/// Pufferlücke kürzer. Die Spindel des Spiels bliebe aber auf ihrer festen Länge, also hinge die
	/// Kette selbst unter Zug durch. Hier wird bei fester Kupplung die kurze Spindellänge so weit
	/// verringert, dass Kette + Spindel genau den Abstand der Haken überbrücken (nie länger als im
	/// Spiel). Rein optisch, läuft bei allen Spielern, weil es nur die Positionen der Wagen nutzt.
	/// </summary>
	internal static class TightChainVisual
	{
		private const float MIN_SCREW = 0.03f;   // m, kürzeste Spindel (Muttern fast aneinander)
		private const float STEP = 0.002f;       // m, kleinere Änderungen ignorieren

		private static readonly FieldInfo? minMaxField = typeof(HackIK).GetField("minMaxLength", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
		private static readonly FieldInfo? nut1Field = typeof(HackIK).GetField("nut1", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
		private static readonly FieldInfo? nut2Field = typeof(HackIK).GetField("nut2", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
		private static readonly FieldInfo? attachedIKField = typeof(ChainCouplerInteraction).GetField("attachedIK", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

		// Typen aus FinalIK (nicht referenziert) → per Reflection, je Typ einmal gesucht
		private static FieldInfo? solverField, bonesField, targetField, boneTransformField;
		private static bool reflectionFailed, warned;

		private sealed class Info
		{
			public HackIK hack = null!;
			public Vector2 orig;
			public bool changed;
			public int seenTick;
		}

		private static readonly Dictionary<int, Info> infos = new Dictionary<int, Info>();
		private static readonly List<int> dead = new List<int>();
		private static int tick;

		/// <summary>Runner, alle 0,25 s (bei allen Spielern).</summary>
		internal static void Tick()
		{
			tick++;
			var s = Main.Active;
			bool active = s.enableBufferSprings && s.bufferShortenCm > 0f && !reflectionFailed;

			var cars = Cars.All;
			for (int i = 0; i < cars.Count; i++)
			{
				Handle(cars[i].frontCoupler, active);
				Handle(cars[i].rearCoupler, active);
			}

			dead.Clear();
			foreach (var pair in infos)
			{
				if (pair.Value.hack == null)
					dead.Add(pair.Key);
				else if (pair.Value.seenTick != tick)
				{
					Restore(pair.Value);
					dead.Add(pair.Key);
				}
			}
			for (int i = 0; i < dead.Count; i++)
				infos.Remove(dead[i]);
		}

		private static void Handle(Coupler coupler, bool active)
		{
			// nur die Seite, deren Kette eingehängt ist
			var chain = coupler != null ? coupler.ChainScript : null;
			if (chain == null || chain.hackIK == null || minMaxField == null)
				return;

			var hack = chain.hackIK;
			int id = hack.GetInstanceID();
			if (!infos.TryGetValue(id, out var info))
			{
				if (!active || chain.CurrentState != ChainCouplerInteraction.State.Attached_Tight)
					return;
				info = new Info { hack = hack, orig = (Vector2)minMaxField.GetValue(hack) };
				infos[id] = info;
			}

			info.seenTick = tick;

			if (!active || chain.CurrentState != ChainCouplerInteraction.State.Attached_Tight)
			{
				Restore(info);
				return;
			}

			if (!TryNeededScrew(chain, hack, out float need))
				return;

			float screw = Mathf.Clamp(need, Mathf.Min(MIN_SCREW, info.orig.x), info.orig.x);
			var cur = (Vector2)minMaxField.GetValue(hack);
			if (Mathf.Abs(cur.x - screw) < STEP)
				return;

			minMaxField.SetValue(hack, new Vector2(screw, info.orig.y));
			info.changed = true;
		}

		/// <summary>Spindellänge, bei der die Kette vom eigenen Haken bis zum Nachbarhaken gerade straff ist.</summary>
		private static bool TryNeededScrew(ChainCouplerInteraction chain, HackIK hack, out float need)
		{
			need = 0f;
			try
			{
				var ik = attachedIKField?.GetValue(chain);
				if (ik == null)
					return false;

				if (solverField == null || solverField.DeclaringType == null || !solverField.DeclaringType.IsInstanceOfType(ik))
					solverField = FindField(ik.GetType(), "solver");
				var solver = solverField?.GetValue(ik);
				if (solver == null)
					return Fail("solver");

				if (bonesField == null || !bonesField.DeclaringType!.IsInstanceOfType(solver))
				{
					bonesField = FindField(solver.GetType(), "bones");
					targetField = FindField(solver.GetType(), "target");
				}

				var bones = bonesField?.GetValue(solver) as Array;
				var target = targetField?.GetValue(solver) as Transform;
				if (bones == null || bones.Length < 2 || target == null)
					return false;

				var nut1 = nut1Field?.GetValue(hack) as Transform;
				var nut2 = nut2Field?.GetValue(hack) as Transform;

				Transform? prev = null;
				float fixedLen = 0f;
				bool screwFound = false;
				for (int i = 0; i < bones.Length; i++)
				{
					var bone = bones.GetValue(i);
					if (bone == null)
						return false;
					if (boneTransformField == null || !boneTransformField.DeclaringType!.IsInstanceOfType(bone))
						boneTransformField = FindField(bone.GetType(), "transform");
					var t = boneTransformField?.GetValue(bone) as Transform;
					if (t == null)
						return Fail("bone transform");

					if (prev != null)
					{
						bool isScrew = (prev == nut1 && t == nut2) || (prev == nut2 && t == nut1);
						if (isScrew) screwFound = true;
						else fixedLen += Vector3.Distance(prev.position, t.position);
					}
					prev = t;
				}

				if (!screwFound)
					return Fail("screw segment");

				var root = boneTransformField!.GetValue(bones.GetValue(0)) as Transform;
				need = Vector3.Distance(root!.position, target.position) - fixedLen;
				return true;
			}
			catch (Exception ex)
			{
				return Fail(ex.Message);
			}
		}

		private static FieldInfo? FindField(Type type, string name)
		{
			for (var t = type; t != null; t = t.BaseType)
			{
				var f = t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
				if (f != null)
					return f;
			}
			return null;
		}

		private static bool Fail(string what)
		{
			reflectionFailed = true;
			if (!warned)
			{
				warned = true;
				ModLog.Warn($"Tight chain visual disabled: chain IK not readable ({what}).");
			}
			return false;
		}

		private static void Restore(Info info)
		{
			if (!info.changed || info.hack == null || minMaxField == null)
				return;
			minMaxField.SetValue(info.hack, info.orig);
			info.changed = false;
		}

		internal static void RestoreAll()
		{
			foreach (var info in infos.Values)
				Restore(info);
		}

		internal static void Clear() => infos.Clear();
	}
}
