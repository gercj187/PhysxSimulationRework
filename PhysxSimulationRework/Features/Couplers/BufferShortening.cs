using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace PhysxSimulationRework
{
	/// <summary>
	/// Kürzere Puffer im entspannten Zustand → Luft zwischen den Puffertellern.
	///
	/// In echt ist eine ganz lose Schraubenkupplung so lang, dass gestreckt 5–10 cm Luft
	/// zwischen den Puffern bleiben. Im Spiel berühren sie sich schon vorher.
	///
	/// Statt die Kupplung zu verlängern (dann erreicht die Kette den Zughaken nicht mehr),
	/// wird die ganz AUSGEFAHRENE Stellung jedes Puffers um den eingestellten Wert nach innen
	/// verschoben. Die ganz EINGEDRÜCKTE Stellung bleibt gleich. Zwei Wagen zusammen haben
	/// also die doppelte Luft.
	///
	/// Umsetzung: TrainBufferController.bufferCompressionRange (= ausgefahrene Stellung des
	/// Puffers, 0 = ganz eingedrückt) wird verkürzt. Das Spiel federt die Puffer damit selbst
	/// richtig ein, und die Pufferfedern dieser Mod rechnen mit derselben Geometrie.
	/// Rein optisch/geometrisch → läuft bei allen Spielern.
	/// </summary>
	internal static class BufferShortening
	{
		private sealed class Info
		{
			public Component ctrl = null!;
			public float original;
			public float applied = -1f;
			public Coupler? coupler;     // Kupplung an diesem Wagenende
		}

		private static readonly Dictionary<int, Info> infos = new Dictionary<int, Info>();
		private static readonly Dictionary<TrainCar, Component[]> carControllers = new Dictionary<TrainCar, Component[]>();

		private static bool searched;
		private static System.Type? ctrlType;
		private static FieldInfo? rangeField;
		private static PropertyInfo? rangeProp;
		private static FieldInfo? otherField;
		private static MethodInfo? updateCompression;

		private static void Search()
		{
			if (searched)
				return;

			searched = true;
			ctrlType = AccessTools.TypeByName("TrainBufferController");
			if (ctrlType == null)
			{
				ModLog.Warn("TrainBufferController not found - buffer shortening disabled");
				return;
			}

			const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
			for (var tp = ctrlType; tp != null; tp = tp.BaseType)
			{
				rangeField ??= tp.GetField("bufferCompressionRange", F);
				rangeProp ??= rangeField == null ? tp.GetProperty("bufferCompressionRange", F) : null;
				otherField ??= tp.GetField("otherBuffers", F);
			}

			updateCompression = AccessTools.Method(ctrlType, "UpdateBufferCompression");

			if (rangeField == null && (rangeProp == null || !rangeProp.CanWrite))
				ModLog.Warn("bufferCompressionRange not writable - buffer shortening disabled");
		}

		private static float GetRange(Component c)
		{
			object? v = rangeField != null ? rangeField.GetValue(c) : rangeProp?.GetValue(c, null);
			return v is float f ? f : 0f;
		}

		private static void SetRange(Component c, float value)
		{
			if (rangeField != null) rangeField.SetValue(c, value);
			else rangeProp?.SetValue(c, value, null);

			// ohne Gegenpuffer setzt das Spiel die Stellung nur bei Änderungen → selbst anstoßen
			try
			{
				if (updateCompression != null && (otherField == null || otherField.GetValue(c) == null))
				{
					var ps = updateCompression.GetParameters();
					updateCompression.Invoke(c, ps.Length == 2 ? new object[] { 0f, 0f } : new object[ps.Length]);
				}
			}
			catch { /* nur Optik */ }
		}

		/// <summary>Runner, alle 0,25 s.</summary>
		internal static void Tick()
		{
			Search();
			if (ctrlType == null || (rangeField == null && rangeProp == null))
				return;

			var s = Main.Active;
			float shift = s.enableBufferSprings ? Mathf.Max(0f, s.bufferShortenCm) / 100f : 0f;
			bool changed = false;

			var cars = Cars.All;
			for (int i = 0; i < cars.Count; i++)
			{
				var car = cars[i];
				if (car == null)
					continue;

				if (!carControllers.TryGetValue(car, out var ctrls))
				{
					ctrls = car.GetComponentsInChildren(ctrlType, true);
					carControllers[car] = ctrls;
				}

				for (int k = 0; k < ctrls.Length; k++)
				{
					var c = ctrls[k];
					if (c == null)
						continue;

					int id = c.GetInstanceID();
					if (!infos.TryGetValue(id, out var info))
					{
						info = new Info { ctrl = c, original = GetRange(c) };
						infos[id] = info;
					}

					if (info.coupler == null)
						info.coupler = NearestCoupler(car, c.transform.position);

					// Fest angezogene Kupplung: Original-Puffer (liegen an, Kette straff wie im Spiel).
					// Lose/ungekuppelt: ausgefahrene Stellung um "shift" nach innen → Luft zwischen den Puffern.
					// immer verkürzt – auch bei fest angezogener Kupplung (Wunsch CJ187)
					float target = shift > 0f ? Mathf.Max(0.01f, info.original - shift) : info.original;

					if (Mathf.Abs(info.applied - target) < 0.0005f)
						continue;

					SetRange(c, target);
					info.applied = target;
					changed = true;
				}
			}

			if (changed)
				BufferSprings.Clear();   // Geometrie neu einlesen

			if (carControllers.Count > Cars.All.Count + 64)
				Cleanup();
		}

		private static Coupler? NearestCoupler(TrainCar car, Vector3 pos)
		{
			var f = car.frontCoupler;
			var r = car.rearCoupler;
			if (f == null) return r;
			if (r == null) return f;
			return (f.transform.position - pos).sqrMagnitude <= (r.transform.position - pos).sqrMagnitude ? f : r;
		}

		private static bool IsTight(Coupler? c)
		{
			if (c == null || !c.IsCoupled())
				return false;

			var state = c.state;
			var other = c.coupledTo;
			return state == ChainCouplerInteraction.State.Attached_Tight
				|| (other != null && other.state == ChainCouplerInteraction.State.Attached_Tight);
		}

		private static void Cleanup()
		{
			var dead = new List<TrainCar>();
			foreach (var car in carControllers.Keys)
				if (car == null) dead.Add(car!);
			foreach (var car in dead)
				carControllers.Remove(car);

			var deadIds = new List<int>();
			foreach (var pair in infos)
				if (pair.Value.ctrl == null) deadIds.Add(pair.Key);
			foreach (var id in deadIds)
				infos.Remove(id);
		}

		internal static void RestoreAll()
		{
			foreach (var info in infos.Values)
			{
				if (info.ctrl != null && info.applied >= 0f)
					SetRange(info.ctrl, info.original);
			}

			infos.Clear();
			carControllers.Clear();
		}

		internal static void Clear()
		{
			infos.Clear();
			carControllers.Clear();
		}
	}
}
