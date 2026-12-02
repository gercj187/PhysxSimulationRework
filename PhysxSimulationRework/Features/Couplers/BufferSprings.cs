using System.Collections.Generic;
using UnityEngine;
using DV;
using DV.CabControls;
using DV.Damage;
using DV.Simulation.Brake;
using DV.Simulation.Cars;
using DV.Utils;
using DV.VFX;
using DV.Wheels;
using HarmonyLib;

namespace PhysxSimulationRework
{
	/// <summary>
	/// Pufferfedern.
	///
	/// Das Spiel federt die Puffer nur OPTISCH (TrainBufferController schiebt die Pufferteller
	/// je nach Abstand der Gegenpuffer ein). Hier wird aus genau derselben Geometrie der
	/// Pufferweg berechnet und eine echte Federkraft auf beide Fahrzeuge gegeben:
	///
	/// • Kraft = Vorspannung + Federhärte × Pufferweg − Dämpfung × Zusammenlaufgeschwindigkeit,
	///   nur solange sich die Puffer berühren, begrenzt auf die Maximalkraft.
	/// • Je Puffer (links/rechts) an seinem Ort → im Bogen auch ein Drehmoment.
	/// • Laufen Wagen auf, drücken sie sich nach dem Lösen wieder auseinander, bis die Puffer frei sind.
	/// • Auch UNGEKUPPELTE Fahrzeuge, deren Puffer sich berühren, federn auseinander.
	/// • Abgestellte, gebremste Züge werden nicht dauerhaft wach gehalten (Performance).
	///
	/// Läuft nur beim Host/Einzelspieler.
	/// </summary>
	internal static class BufferSprings
	{
		/// <summary>Nur Paare in diesem Umkreis um den Spieler werden gefedert (m).</summary>
		private const float RANGE = 1000f;

		/// <summary>Ab diesem Pufferweg werden schlafende Fahrzeuge geweckt (m).</summary>
		private const float WAKE_TRAVEL = 0.005f;

		private sealed class Ends
		{
			public Component? ctrl;     // TrainBufferController
			public float range;         // Pufferhub (m)
			public float offset;        // seitlicher Abstand der Puffer
			public float width;
		}

		private sealed class Pair
		{
			public Coupler a = null!;
			public Coupler b = null!;
			public Rigidbody rbA = null!;
			public Rigidbody rbB = null!;
			public Ends endA = null!;
			public Ends endB = null!;
			public bool coupled;
			public int seenTick;
			public float stuckUntil;     // gebremst und trotzdem gedrückt → bis dahin nicht wecken
			public float wakeSince;
			public float wakeTravel;
		}

		private static readonly Dictionary<long, Pair> pairs = new Dictionary<long, Pair>();
		private static readonly Dictionary<Coupler, Ends> ends = new Dictionary<Coupler, Ends>();
		private static readonly List<long> deadKeys = new List<long>();
		private static System.Reflection.FieldInfo? otherBuffersField;
		private static readonly List<Pair> active = new List<Pair>();
		private static readonly List<int> deadIds = new List<int>();
		private static readonly HashSet<string> reportedMissing = new HashSet<string>();
		private static int tick;

		private static System.Type? controllerType;
		private static System.Reflection.MemberInfo? rangeMember, offsetMember, widthMember;

		// -------------------------------------------------
		// Paare erfassen (Runner, alle 0,5 s)
		// -------------------------------------------------
		internal static void RefreshPairs()
		{
			active.Clear();

			if (!Main.Active.enableBufferSprings || !Net.IsAuthority)
			{
				pairs.Clear();
				return;
			}

			tick++;

			var player = PlayerManager.PlayerTransform;
			Vector3 playerPos = player != null ? player.position : Vector3.zero;
			bool limit = player != null;

			var cars = Cars.All;
			for (int i = 0; i < cars.Count; i++)
			{
				var car = cars[i];
				if (limit && (car.transform.position - playerPos).sqrMagnitude > RANGE * RANGE)
					continue;

				TryAdd(car.frontCoupler);
				TryAdd(car.rearCoupler);
			}

			deadKeys.Clear();
			foreach (var pair in pairs)
			{
				if (pair.Value.seenTick != tick)
					deadKeys.Add(pair.Key);
				else
					active.Add(pair.Value);
			}

			for (int i = 0; i < deadKeys.Count; i++)
				pairs.Remove(deadKeys[i]);

			if (ends.Count > 512)
				ends.Clear();
		}

		private static long Key(Component a, Component b)
		{
			int x = a.GetInstanceID(), y = b.GetInstanceID();
			if (x > y) { int z = x; x = y; y = z; }
			return ((long)x << 32) ^ (uint)y;
		}

		private static void TryAdd(Coupler coupler)
		{
			if (coupler == null || coupler.train == null)
				return;

			Coupler? other;
			bool coupled = coupler.IsCoupled();

			if (coupled)
			{
				// gekuppelt: jedes Paar genau einmal, über die Kupplung mit dem Joint
				if (coupler.rigidCJ == null)
					return;
				other = coupler.coupledTo;
			}
			else
			{
				// ungekuppelt: Gegenpuffer, den das Spiel selbst für die Puffer-Optik nutzt
				other = NearbyCoupler(coupler);
			}

			if (other == null || other.train == null || other.train == coupler.train)
				return;

			// abgerissener Puffer an einem der beiden Enden → keine Pufferkräfte
			if (BufferTearOff.IsTorn(coupler) || BufferTearOff.IsTorn(other))
				return;

			var rbA = coupler.train.rb;
			var rbB = other.train.rb;
			if (rbA == null || rbB == null)
				return;

			var ea = GetEnds(coupler);
			var eb = GetEnds(other);
			if (ea?.ctrl == null || eb?.ctrl == null)
				return;

			long key = Key(ea.ctrl, eb.ctrl);
			if (!pairs.TryGetValue(key, out var p))
			{
				p = new Pair { a = coupler, b = other, endA = ea, endB = eb };
				pairs[key] = p;
			}
			else if (p.seenTick == tick)
			{
				return;   // schon über die andere Seite erfasst
			}

			p.a = coupler;
			p.b = other;
			p.endA = ea;
			p.endB = eb;
			p.rbA = rbA;
			p.rbB = rbB;
			p.coupled = coupled;
			p.seenTick = tick;
		}

		/// <summary>Kupplung des Fahrzeugs, dessen Puffer dem Puffer dieser Seite gegenüberstehen (ungekuppelt).</summary>
		private static Coupler? NearbyCoupler(Coupler coupler)
		{
			var ea = GetEnds(coupler);
			if (ea?.ctrl == null || controllerType == null)
				return null;

			if (otherBuffersField == null)
			{
				for (var tp = controllerType; tp != null && otherBuffersField == null; tp = tp.BaseType)
					otherBuffersField = tp.GetField("otherBuffers", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.DeclaredOnly);
				if (otherBuffersField == null)
					return null;
			}

			var otherCtrl = otherBuffersField.GetValue(ea.ctrl) as Component;
			if (otherCtrl == null)
				return null;

			var car = TrainCar.Resolve(otherCtrl.gameObject);
			if (car == null)
				return null;

			// die Kupplung dieses Wagens, die dem Gegenpuffer am nächsten ist
			var f = car.frontCoupler;
			var r = car.rearCoupler;
			if (f == null) return r;
			if (r == null) return f;
			Vector3 pos = otherCtrl.transform.position;
			return (f.transform.position - pos).sqrMagnitude <= (r.transform.position - pos).sqrMagnitude ? f : r;
		}

		// -------------------------------------------------
		// Puffer-Geometrie des Spiels (TrainBufferController)
		// -------------------------------------------------
		private static Ends? GetEnds(Coupler coupler)
		{
			if (ends.TryGetValue(coupler, out var e) && e.ctrl != null)
				return e;

			if (controllerType == null)
			{
				controllerType = AccessTools.TypeByName("TrainBufferController");
				if (controllerType == null)
				{
					ModLog.Warn("TrainBufferController not found - buffer springs disabled");
					return null;
				}

				rangeMember = Member(controllerType, "bufferCompressionRange");
				offsetMember = Member(controllerType, "sidewaysOffset");
				widthMember = Member(controllerType, "bufferWidth");
			}

			var car = coupler.train;
			Component? best = null;
			float bestDist = float.MaxValue;
			foreach (var c in car.GetComponentsInChildren(controllerType, true))
			{
				float d = (c.transform.position - coupler.transform.position).sqrMagnitude;
				if (d < bestDist) { bestDist = d; best = c; }
			}

			if (best == null || bestDist > 9f)
			{
				string livery = car.carLivery != null ? car.carLivery.id : car.name;
				if (reportedMissing.Add(livery))
					ModLog.Warn($"Buffer springs: no buffers found on {livery}");
				return null;
			}

			e = new Ends
			{
				ctrl = best,
				range = Read(rangeMember, best, 0.1f),
				offset = Read(offsetMember, best, 0.8f),
				width = Read(widthMember, best, 0.265f)
			};

			ends[coupler] = e;
			return e;
		}

		private static System.Reflection.MemberInfo? Member(System.Type type, string name)
		{
			for (var tp = type; tp != null; tp = tp.BaseType)
			{
				const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;
				var f = tp.GetField(name, F);
				if (f != null) return f;
				var pr = tp.GetProperty(name, F);
				if (pr != null) return pr;
			}

			return null;
		}

		private static float Read(System.Reflection.MemberInfo? m, object obj, float fallback)
		{
			try
			{
				object? v = m is System.Reflection.FieldInfo f ? f.GetValue(obj)
					: m is System.Reflection.PropertyInfo pr ? pr.GetValue(obj, null) : null;
				return v is float x && x > 0f ? x : fallback;
			}
			catch { return fallback; }
		}

		/// <summary>
		/// Pufferweg (m, beide Puffer zusammen) links und rechts – gleiche Rechnung wie
		/// TrainBufferController.UpdateBuffers. 0 = Puffer berühren sich nicht.
		/// </summary>
		private static void Travel(Ends ea, Ends eb, out float left, out float right, out Vector3 pointLeft, out Vector3 pointRight)
		{
			var ta = ea.ctrl!.transform;
			var tb = eb.ctrl!.transform;
			Vector3 posB = tb.position;
			Vector3 side = tb.right * eb.offset;

			float angle = Mathf.Deg2Rad * Mathf.Abs(Mathf.DeltaAngle(ta.rotation.eulerAngles.y - tb.rotation.eulerAngles.y - 180f, 0f));
			float sin = Mathf.Sin(angle), cos = Mathf.Cos(angle);
			float corner = sin * eb.width * 0.8f;
			float full = ea.range + cos * eb.range;

			pointLeft = posB + side;
			pointRight = posB - side;
			float zl = ta.InverseTransformPoint(pointLeft).z - corner;
			float zr = ta.InverseTransformPoint(pointRight).z - corner;

			left = Mathf.Clamp(full - zl, 0f, full);
			right = Mathf.Clamp(full - zr, 0f, full);
		}

		/// <summary>
		/// Vorzeichenbehaftete Überdeckung der Puffer (m, Mittel links/rechts): &gt; 0 = eingedrückt,
		/// &lt; 0 = Luft. <paramref name="full"/> = Überdeckung bei ganz eingedrückten Puffern.
		/// </summary>
		internal static bool Overlap(Coupler coupler, out float overlap, out float full)
		{
			overlap = 0f; full = 0f;
			if (coupler == null || coupler.coupledTo == null)
				return false;

			var ea = GetEnds(coupler);
			var eb = GetEnds(coupler.coupledTo);
			if (ea?.ctrl == null || eb?.ctrl == null)
				return false;

			var ta = ea.ctrl.transform;
			var tb = eb.ctrl.transform;
			Vector3 side = tb.right * eb.offset;
			float angle = Mathf.Deg2Rad * Mathf.Abs(Mathf.DeltaAngle(ta.rotation.eulerAngles.y - tb.rotation.eulerAngles.y - 180f, 0f));
			float corner = Mathf.Sin(angle) * eb.width * 0.8f;
			full = ea.range + Mathf.Cos(angle) * eb.range;

			float zl = ta.InverseTransformPoint(tb.position + side).z - corner;
			float zr = ta.InverseTransformPoint(tb.position - side).z - corner;
			overlap = full - 0.5f * (zl + zr);
			return true;
		}

		/// <summary>Drücken sich die Puffer dieser Kupplung gerade zusammen? (für die Spindel-Sperre)</summary>
		internal static bool IsCompressed(Coupler coupler, float minTravel = 0.002f)
		{
			if (coupler == null || coupler.coupledTo == null)
				return false;

			var ea = GetEnds(coupler);
			var eb = GetEnds(coupler.coupledTo);
			if (ea == null || eb == null)
				return false;

			Travel(ea, eb, out float l, out float r, out _, out _);
			return Mathf.Max(l, r) > minTravel;
		}

		// -------------------------------------------------
		// Kräfte (Runner.FixedUpdate)
		// -------------------------------------------------
		internal static void FixedTick()
		{
			if (active.Count == 0)
				return;

			var s = Main.Active;
			if (!s.enableBufferSprings || !Net.IsAuthority)
				return;

			float preload = s.bufferPreloadKN * 1000f * 0.5f;    // je Puffer
			float stiffness = s.bufferStiffnessKNm * 1000f * 0.5f;
			float damping = s.bufferDampingKNsm * 1000f * 0.5f;
			float maxForce = s.bufferMaxForceKN * 1000f * 0.5f;
			float now = Time.time;

			for (int i = 0; i < active.Count; i++)
			{
				var p = active[i];

				if (p.a == null || p.b == null || p.rbA == null || p.rbB == null || p.endA.ctrl == null || p.endB.ctrl == null)
					continue;

				// Paar noch gültig? (gekuppelt: noch dieselbe Kupplung; ungekuppelt: nicht inzwischen gekuppelt)
				if (p.coupled ? p.a.coupledTo != p.b : p.a.IsCoupled())
					continue;

				// fest gekuppelt: wie im Original (keine zusätzliche Pufferkraft)
				if (p.coupled && (p.a.state == ChainCouplerInteraction.State.Attached_Tight || p.b.state == ChainCouplerInteraction.State.Attached_Tight))
					continue;

				var carA = p.a.train;
				var carB = p.b.train;
				if (carA == null || carB == null || carA.derailed || carB.derailed)
					continue;

				if (p.rbA.isKinematic || p.rbB.isKinematic)
					continue;

				Travel(p.endA, p.endB, out float left, out float right, out Vector3 pl, out Vector3 pr);
				float travel = Mathf.Max(left, right);
				if (travel <= 0f)
					continue;

				// Schlafende Fahrzeuge nur wecken, wenn sie sich auch bewegen lassen
				bool sleeping = p.rbA.IsSleeping() && p.rbB.IsSleeping();
				if (sleeping)
				{
					if (travel < WAKE_TRAVEL || now < p.stuckUntil)
						continue;

					p.wakeSince = now;
					p.wakeTravel = travel;
				}
				else if (p.wakeSince > 0f && now - p.wakeSince > 2f)
				{
					// 2 s gedrückt und keinen Millimeter auseinander → gebremst; 20 s in Ruhe lassen
					if (p.wakeTravel - travel < 0.001f)
						p.stuckUntil = now + 20f;

					p.wakeSince = 0f;
				}

				Vector3 outA = p.endA.ctrl.transform.forward;   // von A zu B
				Vector3 outB = p.endB.ctrl.transform.forward;   // von B zu A

				Push(p, left, pl, outA, outB, preload, stiffness, damping, maxForce);
				Push(p, right, pr, outA, outB, preload, stiffness, damping, maxForce);
			}
		}

		private static void Push(Pair p, float travel, Vector3 point, Vector3 outA, Vector3 outB,
			float preload, float stiffness, float damping, float maxForce)
		{
			if (travel <= 0f)
				return;

			// > 0: Puffer laufen zusammen
			float closing = Vector3.Dot(p.rbA.GetPointVelocity(point) - p.rbB.GetPointVelocity(point), outA);

			// Dämpfung: beim Zusammenlaufen mehr Kraft, beim Auseinanderlaufen weniger (kein Zurückschnellen)
			float force = preload + stiffness * travel + damping * closing;
			force = Mathf.Clamp(force, 0f, maxForce);
			if (force <= 0f)
				return;

			p.rbA.AddForceAtPosition(-outA * force, point, ForceMode.Force);
			p.rbB.AddForceAtPosition(-outB * force, point, ForceMode.Force);
		}

		internal static void Clear()
		{
			pairs.Clear();
			ends.Clear();
			active.Clear();
		}
	}
}
