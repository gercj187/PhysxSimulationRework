using System.Collections.Generic;
using UnityEngine;

namespace PhysxSimulationRework
{
	/// <summary>
	/// Fest angezogene Kupplung: Puffer liegen an – trotz verkürzter Puffer.
	///
	/// "Puffer verkürzen" schiebt die ausgefahrene Stellung jedes Puffers nach innen (gibt bei loser
	/// Kupplung die echte Luft zwischen den Puffern). Das Spiel macht eine fest gedrehte Kupplung zu
	/// einer starren Verbindung mit fester Länge – mit verkürzten Puffern bliebe dort eine Lücke.
	///
	/// Hier wird bei fester Kupplung einmal die Lücke zwischen den (verkürzten) Puffern gemessen und
	/// die Kupplung um genau diese Lücke plus 0,5 cm Anlage kürzer gemacht. Die Puffer selbst bleiben
	/// unverändert, das Spiel/Limit des Joints auch. Lose Kupplung: wie im Spiel.
	///
	/// Läuft nur beim Host/Einzelspieler. Ändert das Spiel den Joint selbst (Spindel drehen), werden
	/// dessen Werte übernommen und nichts überschrieben.
	/// </summary>
	internal static class TightCouplingGap
	{
		private const float CONTACT = 0.005f;      // m Pufferanlage
		private const float SETTLE = 1.0f;         // s nach dem Festdrehen erst messen
		private const float MAX_SHORTEN = 0.25f;   // m Sicherheitsgrenze

		private sealed class Info
		{
			public ConfigurableJoint joint = null!;
			public Vector3 origAnchor;
			public bool applied;
			public Vector3 appliedAnchor;
			public float shortened;
			public float tightSince;
			public float setting;
			public int seenTick;
		}

		private static readonly Dictionary<int, Info> infos = new Dictionary<int, Info>();
		private static readonly List<int> dead = new List<int>();
		private static int tick;

		/// <summary>Runner, alle 0,25 s.</summary>
		internal static void Tick()
		{
			tick++;
			var s = Main.Active;
			bool active = s.enableBufferSprings && s.bufferShortenCm > 0f && Net.IsAuthority;

			var cars = Cars.All;
			for (int i = 0; i < cars.Count; i++)
			{
				Handle(cars[i].frontCoupler, active, s.bufferShortenCm);
				Handle(cars[i].rearCoupler, active, s.bufferShortenCm);
			}

			dead.Clear();
			foreach (var pair in infos)
				if (pair.Value.joint == null || pair.Value.seenTick != tick)
					dead.Add(pair.Key);
			for (int i = 0; i < dead.Count; i++)
				infos.Remove(dead[i]);
		}

		private static void Handle(Coupler coupler, bool active, float setting)
		{
			if (coupler == null || !coupler.IsCoupled())
				return;

			var joint = coupler.rigidCJ;
			if (joint == null || joint.connectedBody == null)
				return;

			int id = joint.GetInstanceID();
			if (!infos.TryGetValue(id, out var info))
			{
				info = new Info { joint = joint };
				infos[id] = info;
			}

			info.seenTick = tick;

			// Spiel hat den Joint selbst umgestellt → unsere Änderung ist weg
			if (info.applied && (joint.connectedAnchor - info.appliedAnchor).sqrMagnitude > 1e-8f)
				info.applied = false;

			var other = coupler.coupledTo;
			bool tight = coupler.state == ChainCouplerInteraction.State.Attached_Tight
				|| (other != null && other.state == ChainCouplerInteraction.State.Attached_Tight);

			if (!active || !tight || (info.applied && Mathf.Abs(info.setting - setting) > 0.001f))
			{
				Restore(info);
				info.tightSince = 0f;
				return;
			}

			if (info.applied)
				return;

			if (info.tightSince <= 0f)
			{
				info.tightSince = Time.time;
				return;
			}

			if (Time.time - info.tightSince < SETTLE)
				return;

			// Lücke zwischen den Puffern bei der starren Länge des Spiels
			if (!BufferSprings.Overlap(coupler, out float overlap, out _))
				return;

			// Mehr Lücke als die Verkürzung beider Puffer (+2 cm) kann nur heißen: die Wagen sind
			// noch nicht zusammengezogen (gerade gekuppelt, in Bewegung). Dann später neu messen –
			// sonst würde die Kupplung z. B. um 25 cm gekürzt und die Puffer hart zusammengepresst.
			float maxGap = 2f * setting / 100f + 0.02f;
			if (-overlap > maxGap)
			{
				info.tightSince = Time.time;
				return;
			}

			float shorten = Mathf.Clamp(-overlap + CONTACT, 0f, Mathf.Min(MAX_SHORTEN, maxGap + CONTACT));
			if (shorten < 0.002f)
				return;   // liegen schon an

			Coupler? connectedSide = null;
			if (other != null && other.train != null && other.train.rb == joint.connectedBody) connectedSide = other;
			else if (coupler.train != null && coupler.train.rb == joint.connectedBody) connectedSide = coupler;
			if (connectedSide == null)
				return;

			info.origAnchor = joint.connectedAnchor;

			var bodyT = joint.connectedBody.transform;
			var carT = connectedSide.train.transform;
			Vector3 outwardB = bodyT.InverseTransformDirection(connectedSide.isFrontCoupler ? carT.forward : -carT.forward);

			// Anker am Nachbarwagen nach innen (weg vom Joint-Wagen) → Kupplung um "shorten" kürzer
			joint.autoConfigureConnectedAnchor = false;
			joint.connectedAnchor = info.origAnchor - outwardB * shorten;

			info.applied = true;
			info.appliedAnchor = joint.connectedAnchor;
			info.shortened = shorten;
			info.setting = setting;

			if (ModLog.CouplerOn)
				ModLog.Coupler($"Tight coupling shortened by {shorten * 100f:F1} cm (buffer gap {-overlap * 100f:F1} cm) | car={coupler.train?.ID}");
		}

		private static void Restore(Info info)
		{
			if (!info.applied || info.joint == null)
				return;

			if ((info.joint.connectedAnchor - info.appliedAnchor).sqrMagnitude < 1e-8f)
				info.joint.connectedAnchor = info.origAnchor;

			info.applied = false;
		}

		internal static void RestoreAll()
		{
			foreach (var info in infos.Values)
				Restore(info);
		}

		internal static void Clear() => infos.Clear();
	}
}
