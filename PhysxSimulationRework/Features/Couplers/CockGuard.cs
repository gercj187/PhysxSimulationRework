using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace PhysxSimulationRework
{
	/// <summary>
	/// Ein Kupplungsbruch darf die Absperrhähne der Bremsschläuche NICHT schließen.
	///
	/// Das Spiel schließt beim programmgesteuerten Entkuppeln (nicht per Hand an der Kette)
	/// die Hähne, damit der Zug nicht zwangsbremst. Bei einem Bruch soll aber genau das passieren:
	/// Schläuche reißen ab, die offenen Hähne entlüften die Leitung → Schnellbremsung.
	///
	/// Vor jedem Entkuppeln durch Bruch (oder durch diese Mod) werden die Hahnstellungen beider
	/// Seiten gemerkt und danach – auch noch eine Sekunde lang, falls das Spiel verzögert
	/// schließt – wiederhergestellt. Entkuppeln per Hand bleibt unberührt.
	/// </summary>
	internal static class CockGuard
	{
		private const float WATCH_SECONDS = 1.5f;

		/// <summary>Gesetzt, während diese Mod selbst entkuppelt (gebrochene Kette).</summary>
		internal static bool OwnUncouple;

		private sealed class Watch
		{
			public Coupler coupler = null!;
			public bool open;
			public float until;
		}

		private static readonly List<Watch> watches = new List<Watch>();

		private static bool searched;
		private static PropertyInfo? isCockOpen;     // Coupler.IsCockOpen (setzt auch den Hebel)
		private static FieldInfo? hoseField;          // Coupler.hoseAndCock
		private static FieldInfo? cockField;          // HoseAndCock.cockOpen
		private static PropertyInfo? cockProp;

		private static void Search()
		{
			if (searched)
				return;

			searched = true;
			const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

			isCockOpen = typeof(Coupler).GetProperty("IsCockOpen", F);
			if (isCockOpen != null && (!isCockOpen.CanRead || isCockOpen.PropertyType != typeof(bool)))
				isCockOpen = null;

			foreach (var f in typeof(Coupler).GetFields(F))
			{
				if (f.FieldType.Name == "HoseAndCock")
				{
					hoseField = f;
					cockField = f.FieldType.GetField("cockOpen", F);
					if (cockField == null)
						cockProp = f.FieldType.GetProperty("cockOpen", F);
					break;
				}
			}

			if (isCockOpen == null && hoseField == null)
				ModLog.Warn("Angle cock access not found - a coupler break may close the cocks");
		}

		/// <summary>Bremsschlauch (HoseAndCock) einer Kupplung, oder null.</summary>
		internal static object? Hose(Coupler c)
		{
			Search();
			try { return c != null ? hoseField?.GetValue(c) : null; }
			catch { return null; }
		}

		internal static bool? Get(Coupler c)
		{
			Search();
			try
			{
				if (isCockOpen != null)
					return (bool)isCockOpen.GetValue(c, null);

				var hose = hoseField?.GetValue(c);
				if (hose == null)
					return null;

				object? v = cockField != null ? cockField.GetValue(hose) : cockProp?.GetValue(hose, null);
				return v is bool b ? b : (bool?)null;
			}
			catch { return null; }
		}

		private static void Set(Coupler c, bool open)
		{
			try
			{
				if (isCockOpen != null && isCockOpen.CanWrite)
				{
					isCockOpen.SetValue(c, open, null);
					return;
				}

				var hose = hoseField?.GetValue(c);
				if (hose == null)
					return;

				if (cockField != null) cockField.SetValue(hose, open);
				else if (cockProp != null && cockProp.CanWrite) cockProp.SetValue(hose, open, null);
			}
			catch (Exception ex)
			{
				ModLog.Warn($"Restoring angle cock failed: {ex.Message}");
			}
		}

		internal static void Remember(Coupler? c)
		{
			if (c == null)
				return;

			var open = Get(c);
			if (open == null)
				return;

			watches.RemoveAll(w => w.coupler == c);
			watches.Add(new Watch { coupler = c, open = open.Value, until = Time.time + WATCH_SECONDS });
		}

		/// <summary>Runner.Update: geschlossene Hähne wieder öffnen (bzw. Stellung halten).</summary>
		internal static void Update()
		{
			if (watches.Count == 0)
				return;

			float now = Time.time;
			for (int i = watches.Count - 1; i >= 0; i--)
			{
				var w = watches[i];
				if (w.coupler == null || now > w.until)
				{
					watches.RemoveAt(i);
					continue;
				}

				var current = Get(w.coupler);
				if (current != null && current.Value != w.open)
				{
					Set(w.coupler, w.open);
					if (ModLog.CouplerOn)
						ModLog.Coupler($"Angle cock of {w.coupler.train?.ID} ({(w.coupler.isFrontCoupler ? "front" : "rear")}) restored to {(w.open ? "open" : "closed")} after coupler break");
				}
			}
		}

		internal static void Clear() => watches.Clear();

		[HarmonyPatch]
		private static class Coupler_Uncouple_Patch
		{
			private static MethodBase? target;

			[HarmonyPrepare]
			private static bool Prepare()
			{
				target = AccessTools.Method(typeof(Coupler), "Uncouple");
				if (target == null)
					ModLog.Warn("Coupler.Uncouple not found - angle cocks are not protected on coupler breaks");
				return target != null;
			}

			[HarmonyTargetMethod]
			private static MethodBase TargetMethod() => target!;

			// Parameter: playAudio, calledOnOtherCoupler, dueToBrokenCouple, viaChainInteraction
			private static void Prefix(Coupler __instance, object[] __args)
			{
				if (!Main.Enabled || __instance == null)
					return;

				bool dueToBroken = __args.Length > 2 && __args[2] is bool b && b;
				if (!dueToBroken && !OwnUncouple)
					return;

				Remember(__instance);
				Remember(__instance.coupledTo);
			}

			private static void Postfix()
			{
				// sofort zurückstellen, Rest erledigt Update (falls das Spiel verzögert schließt)
				if (watches.Count > 0)
					Update();
			}
		}
	}
}
