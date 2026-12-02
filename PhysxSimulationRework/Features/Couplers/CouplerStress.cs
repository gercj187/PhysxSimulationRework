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
	/// Kupplungsbruch durch Zugkraft.
	///
	/// GEÄNDERT gegenüber der alten Version:
	/// • kein Postfix mehr auf DrivingForce.FixedUpdate (lief pro Lok und Physik-Tick über den
	///   ganzen Zug, inkl. AccessTools.Field bei jedem Aufruf) – stattdessen 4× pro Sekunde ein
	///   Durchlauf über alle Kupplungen, breakForce wird nur bei Zustandswechseln geschrieben
	/// • Vanilla-Werte werden beim Abschalten zurückgeschrieben
	/// • die Schwächung nach einer Entgleisung wird nicht mehr im nächsten Tick überschrieben
	/// • Schaden bekommt der Wagen, dessen Kette gerissen ist (nicht mehr "der erste in der Liste")
	/// • nur der Host/Einzelspieler wertet Brüche aus (die Multiplayer-Mod verteilt das Entkuppeln)
	/// </summary>
	internal static class CouplerStress
	{
		internal const float BODY_DAMAGE_ON_BREAK = 500f;

		private sealed class JointInfo
		{
			public ConfigurableJoint joint = null!;
			public GameObject go = null!;             // Träger des Joints (bleibt, wenn der Joint zerstört wird)
			public Coupler owner = null!;
			public Coupler? chainOwner;
			public float vanillaForce;
			public float vanillaTorque;
			public bool applied;
			public float appliedLimit;
			public int seenTick;
			public float graceUntil;
			public ChainCouplerInteraction.State lastState;
			public bool loosenTried;
			public float smoothForce;      // geglättete Kupplungskraft (N), ohne kurze Spitzen
			public float lastCompressed;   // zuletzt Puffer gedrückt (Time.time)
		}

		/// <summary>
		/// "Unzerstörbar" – bewusst ENDLICH: PhysX meldet die Kraft eines Joints (currentForce)
		/// nur, wenn er brechen kann. Mit Unendlich war die Kraft fester Kupplungen immer 0
		/// (Zughaken federte nicht, Spindel-Sperre falsch).
		/// </summary>
		internal const float UNBREAKABLE = 1e10f;

		/// <summary>Ab dieser (geglätteten) Zugkraft lässt sich die Spindel nicht mehr drehen (N).</summary>
		private const float SCREW_BLOCK_FORCE = 60000f;

		/// <summary>So lange nach dem Kuppeln bzw. Fest-/Losdrehen kann eine Kupplung nicht brechen (s).</summary>
		internal const float COUPLE_GRACE_SECONDS = 2f;

		/// <summary>Bruchgrenze einer Kupplung an einem entgleisten Wagen, Anteil der normalen Grenze.</summary>
		private const float DERAILED_BREAK_FACTOR = 0.3f;

		private static readonly Dictionary<int, JointInfo> joints = new Dictionary<int, JointInfo>();
		private static readonly HashSet<int> derailWeakened = new HashSet<int>();
		private static readonly List<int> deadIds = new List<int>();
		private static int tick;

		// -------------------------------------------------
		// Regelmäßiger Durchlauf (Runner, alle 0,25 s)
		// -------------------------------------------------
		internal static void Tick()
		{
			tick++;

			var s = Main.Active;
			bool active = s.enableCouplerFailure && Net.IsAuthority;

			var cars = Cars.All;
			for (int c = 0; c < cars.Count; c++)
			{
				var car = cars[c];
				Scan(car.frontCoupler, active, s);
				Scan(car.rearCoupler, active, s);
			}

			// Joints, die es nicht mehr gibt (entkuppelt, Wagen gelöscht), entfernen
			deadIds.Clear();
			foreach (var pair in joints)
			{
				if (pair.Value.joint == null && pendingBreaks.Count > 0)
					continue;   // wird gleich von ResolveBreaks ausgewertet

				if (pair.Value.joint == null || pair.Value.seenTick != tick)
					deadIds.Add(pair.Key);
			}

			for (int i = 0; i < deadIds.Count; i++)
			{
				joints.Remove(deadIds[i]);
				derailWeakened.Remove(deadIds[i]);
			}
		}

		private static void Scan(Coupler coupler, bool active, Settings s)
		{
			if (coupler == null || !coupler.IsCoupled())
				return;

			var joint = coupler.rigidCJ;
			if (joint == null)
				return;

			int id = joint.GetInstanceID();

			if (!joints.TryGetValue(id, out var info))
			{
				info = new JointInfo
				{
					joint = joint,
					go = joint.gameObject,
					owner = coupler,
					vanillaForce = joint.breakForce,
					vanillaTorque = joint.breakTorque,
					graceUntil = Time.time + COUPLE_GRACE_SECONDS,
					lastState = coupler.state
				};

				joints[id] = info;

				if (joint.GetComponent<CouplerJointBreakListener>() == null)
					joint.gameObject.AddComponent<CouplerJointBreakListener>();

				if (ModLog.CouplerOn) ModLog.Coupler($"Joint registered | id={id} | car={coupler.train?.ID}");
			}

			info.seenTick = tick;

			// Kraft glätten (Stöße beim Kuppeln/Anfahren sind kein Dauerzug) und Schub merken
			info.smoothForce = Mathf.Lerp(info.smoothForce, joint.currentForce.magnitude, 0.35f);
			if (BufferSprings.IsCompressed(coupler))
				info.lastCompressed = Time.time;

			var chainOwner = Cars.ChainOwner(coupler);
			if (chainOwner != null)
				info.chainOwner = chainOwner;

			// Fest- oder Losdrehen = neu gekuppelt → Schonzeit
			var state = info.owner.state;
			if (state != info.lastState)
			{
				info.lastState = state;
				if (state == ChainCouplerInteraction.State.Attached_Loose || state == ChainCouplerInteraction.State.Attached_Tight)
				{
					info.graceUntil = Time.time + COUPLE_GRACE_SECONDS;
					info.applied = false;
				}
			}

			// Entgleister Wagen am Verband → Kupplung lose (lang und empfindlich)
			if (active && state == ChainCouplerInteraction.State.Attached_Tight && !info.loosenTried && !derailWeakened.Contains(id) && IsDerailed(coupler))
			{
				info.loosenTried = true;
				derailWeakened.Add(id);
				ChainLoosening.Loosen(coupler, chainOwner);
			}

			Apply(id, info, active, s);
		}

		/// <summary>
		/// Steht die Kupplung wirklich unter ZUG? Nein, wenn: gerade gekuppelt/gedreht (Schonzeit),
		/// in der letzten Sekunde die Puffer gedrückt waren (Lok drückt gegen), oder die geglättete
		/// Kraft unter der Grenze liegt.
		/// </summary>
		internal static bool UnderTension(Coupler coupler, out float force)
		{
			force = 0f;
			var joint = Cars.PairJoint(coupler, out _);
			if (joint == null || !joints.TryGetValue(joint.GetInstanceID(), out var info))
				return false;

			force = info.smoothForce;
			if (Time.time < info.graceUntil || Time.time - info.lastCompressed < 1f)
				return false;

			if (BufferSprings.IsCompressed(coupler))
				return false;

			return info.smoothForce >= SCREW_BLOCK_FORCE;
		}

		private static bool IsDerailed(Coupler coupler)
		{
			var a = coupler.train;
			var b = coupler.coupledTo != null ? coupler.coupledTo.train : null;
			return (a != null && a.derailed) || (b != null && b.derailed);
		}

		/// <summary>Sofort beim Kuppeln (Harmony): Joint mit Schonzeit erfassen, bevor eine Zugspitze ihn zerreißt.</summary>
		internal static void OnCoupled(Coupler coupler)
		{
			if (coupler == null || !Net.IsAuthority)
				return;

			var joint = Cars.PairJoint(coupler, out _);
			if (joint == null)
				return;

			int id = joint.GetInstanceID();
			if (joints.TryGetValue(id, out var info))
			{
				info.graceUntil = Time.time + COUPLE_GRACE_SECONDS;
				info.applied = false;
				info.loosenTried = false;
			}

			// unzerstörbar, bis der nächste Durchlauf die Schonzeit auswertet
			if (Main.Active.enableCouplerFailure)
			{
				joint.breakForce = UNBREAKABLE;
				joint.breakTorque = UNBREAKABLE;
			}

			if (ModLog.CouplerOn) ModLog.Coupler($"Coupled | car={coupler.train?.ID} | grace {COUPLE_GRACE_SECONDS:F0} s");
		}

		private static void Apply(int id, JointInfo info, bool active, Settings s)
		{
			var joint = info.joint;

			if (!active)
			{
				if (info.applied)
				{
					joint.breakForce = info.vanillaForce;
					joint.breakTorque = info.vanillaTorque;
					info.applied = false;
				}

				return;
			}

			// Nur lose Kupplungen können durch Zug brechen; fest angezogene und alle
			// Übergangszustände sind unzerstörbar (wie bisher).
			// Entgleist (falls das Losdrehen nicht ging) zählt ebenfalls als lose.
			// Direkt nach dem Kuppeln/Fest-/Losdrehen: Schonzeit.
			// Entgleist (auch schon entgleist geladen): Kupplung bricht viel leichter – ein mitgeschleifter
			// Wagen springt über Schwellen, Übergänge und Brücken und reißt die Kupplung irgendwann ab.
			var other = info.owner.coupledTo;
			bool derailedNow = (info.owner.train != null && info.owner.train.derailed)
				|| (other != null && other.train != null && other.train.derailed);

			bool loose = info.owner.state == ChainCouplerInteraction.State.Attached_Loose
				|| ((derailWeakened.Contains(id) || derailedNow) && info.owner.state == ChainCouplerInteraction.State.Attached_Tight);

			float target = loose && Time.time >= info.graceUntil
				? s.customBreakForce * (derailedNow ? DERAILED_BREAK_FACTOR : 1f)
				: UNBREAKABLE;

			if (info.applied && target == info.appliedLimit)
				return;

			joint.breakForce = target;
			joint.breakTorque = target;
			info.applied = true;
			info.appliedLimit = target;
		}

		internal static void RestoreAll()
		{
			foreach (var info in joints.Values)
			{
				if (info.joint == null || !info.applied)
					continue;

				info.joint.breakForce = info.vanillaForce;
				info.joint.breakTorque = info.vanillaTorque;
				info.applied = false;
			}
		}

		internal static void Clear()
		{
			joints.Clear();
			derailWeakened.Clear();
		}

		// -------------------------------------------------
		// Entgleisung schwächt alle Kupplungen des Wagens
		// -------------------------------------------------
		internal static void WeakenAfterDerail(TrainCar car)
		{
			if (car == null || !Net.IsAuthority || !Main.Active.enableCouplerFailure)
				return;

			WeakenCoupler(car, car.frontCoupler);
			WeakenCoupler(car, car.rearCoupler);
		}

		private static void WeakenCoupler(TrainCar car, Coupler coupler)
		{
			if (coupler == null || !coupler.IsCoupled())
				return;

			var joint = Cars.PairJoint(coupler, out _);
			if (joint == null)
				return;

			int id = joint.GetInstanceID();
			derailWeakened.Add(id);

			if (joint.GetComponent<CouplerJointBreakListener>() == null)
				joint.gameObject.AddComponent<CouplerJointBreakListener>();

			if (coupler.state == ChainCouplerInteraction.State.Attached_Tight)
			{
				if (joints.TryGetValue(id, out var info))
					info.loosenTried = true;

				ChainLoosening.Loosen(coupler, Cars.ChainOwner(coupler));
			}

			if (ModLog.DerailOn) ModLog.Derail($"Coupler set loose by derailment | Car={car.ID} | State={coupler.state}");
		}

		// -------------------------------------------------
		// Bruch (aus CouplerJointBreakListener)
		// -------------------------------------------------
		private struct PendingBreak
		{
			public GameObject go;
			public float force;
			public int frame;
		}

		private static readonly List<PendingBreak> pendingBreaks = new List<PendingBreak>();

		/// <summary>
		/// Unity meldet nur, DASS auf diesem Objekt irgendein Joint gerissen ist (auch Joints des
		/// Spiels selbst, z. B. der weiche Hilfs-Joint beim Ankuppeln!). Welcher es war, sieht man
		/// erst im nächsten Frame: der gerissene Joint ist dann zerstört. Also nur vormerken.
		/// </summary>
		internal static void OnJointBreak(GameObject go, float breakForce)
		{
			if (!Net.IsAuthority || go == null)
				return;

			pendingBreaks.Add(new PendingBreak { go = go, force = breakForce, frame = Time.frameCount });

			// Hahnstellungen JETZT merken – das Spiel kann beim Entkuppeln die Hähne schließen,
			// bevor der Bruch im nächsten Frame ausgewertet ist
			foreach (var info in joints.Values)
			{
				if (info.go == go && info.owner != null)
				{
					CockGuard.Remember(info.owner);
					CockGuard.Remember(info.owner.coupledTo);
				}
			}
		}

		/// <summary>Runner.Update: vorgemerkte Brüche auswerten (frühestens im nächsten Frame).</summary>
		internal static void ResolveBreaks()
		{
			if (pendingBreaks.Count == 0)
				return;

			int frame = Time.frameCount;
			for (int b = pendingBreaks.Count - 1; b >= 0; b--)
			{
				var pb = pendingBreaks[b];
				if (frame <= pb.frame)
					continue;

				pendingBreaks.RemoveAt(b);

				bool found = false;
				foreach (var pair in joints)
				{
					var info = pair.Value;
					// genau der registrierte Kupplungs-Joint, der jetzt zerstört ist
					if (info.go == pb.go && info.joint == null)
					{
						// nur ein Joint mit UNSEREM endlichen Limit kann durch Überlast gerissen sein
						// (Schonzeit/fest = unendlich → anders entfernt, z. B. normal abgekuppelt)
						if (!info.applied || info.appliedLimit >= UNBREAKABLE)
							continue;

						found = true;
						deadIds.Clear();
						deadIds.Add(pair.Key);
						HandleBroken(pair.Key, info, pb.force);
						break;
					}
				}

				if (found)
					joints.Remove(deadIds[0]);
				else if (ModLog.CouplerOn)
					ModLog.Coupler($"Joint break on {pb.go?.name} ignored - not a coupler joint (force {pb.force / 1000f:F0} kN)");
			}
		}

		private static void HandleBroken(int brokenId, JointInfo broken, float breakForce)
		{
			if (ModLog.CouplerOn)
				ModLog.Coupler($"Joint break identified | force={breakForce / 1000f:F0} kN | limit={broken.appliedLimit / 1000f:F0} kN");

			bool causedByDerailment = derailWeakened.Remove(brokenId);

			var s = Main.Active;
			var chainCoupler = broken.chainOwner ?? Cars.ChainOwner(broken.owner) ?? broken.owner;
			var car = chainCoupler.train;

			if (ModLog.CouplerOn)
				ModLog.Coupler($"Joint BROKE | id={brokenId} | force={breakForce / 1000f:F0} kN | chain of {car?.ID} ({(chainCoupler.isFrontCoupler ? "front" : "rear")}) | derail={causedByDerailment}");

			if (car == null)
				return;

			// Schaden nur bei einem echten Überlastbruch
			if (!causedByDerailment && s.enableCouplerFailure && s.enableStressCouplerBodyDamage)
			{
				if (Cars.ApplyBodyDamage(car, BODY_DAMAGE_ON_BREAK) && ModLog.CouplerOn)
					ModLog.Coupler($"Coupler-break body damage applied | Car={car.ID} | {BODY_DAMAGE_ON_BREAK / 10000f:P2}");
			}

			// Die Kette ist in beiden Fällen gerissen
			if (s.enableBrokenChains)
				BrokenChains.MarkBroken(chainCoupler);

			// Puffer können an beiden Wagen abreißen
			var partner = chainCoupler.coupledTo ?? (broken.owner != chainCoupler ? broken.owner : null);
			BufferTearOff.OnCouplerBroken(chainCoupler, partner);
		}
	}

	internal sealed class CouplerJointBreakListener : MonoBehaviour
	{
		private void OnJointBreak(float breakForce)
		{
			if (!Main.Enabled)
				return;

			CouplerStress.OnJointBreak(gameObject, breakForce);
		}
	}

	// -------------------------------------------------
	// Fehler des Spiels: falsche Zugtrennung neben einem echten Bruch
	// -------------------------------------------------
	/// <summary>
	/// Jeder Wagen hat zwei CouplerBreakDetector (vorne/hinten) auf seinem GameObject. Reißt dort
	/// IRGENDEIN Joint, prüfen beide einen Frame später "gekuppelt und rigidCJ == null" und kuppeln
	/// dann ab. Der Joint eines Paars liegt aber nur an EINER Kupplung – hat der Nachbar ihn angelegt,
	/// ist rigidCJ der eigenen Kupplung immer null. Folge: Bricht vorne die Kupplung, wurde auch
	/// hinten getrennt (ohne Bruch, ohne Schaden, Kette hängt nur herunter).
	/// Ein Detektor, dessen Kupplung im Moment des Bruchs keinen eigenen Joint hat, kann nicht
	/// gemeint sein → er wertet den Bruch nicht aus. Der Detektor an der Joint-Seite bleibt aktiv.
	/// </summary>
	[HarmonyPatch(typeof(CouplerBreakDetector), "OnJointBreak")]
	internal static class CouplerBreakDetector_OnJointBreak_Patch
	{
		[HarmonyPrefix]
		private static bool Prefix(CouplerBreakDetector __instance)
		{
			var coupler = __instance != null ? __instance.motherCoupler : null;
			if (coupler == null)
				return true;

			if (coupler.rigidCJ != null)
				return true;   // diese Kupplung trägt einen Joint → kann der gerissene sein

			if (ModLog.CouplerOn && coupler.IsCoupled())
				ModLog.Coupler($"Ignored false break check on {coupler.train?.ID} ({(coupler.isFrontCoupler ? "front" : "rear")}) - joint lives on the neighbour");
			return false;
		}
	}

	[HarmonyPatch(typeof(TrainCar), "Derail")]
	internal static class TrainCar_Derail_Patch
	{
		private static void Postfix(TrainCar __instance)
		{
			CouplerStress.WeakenAfterDerail(__instance);
		}
	}

	// (Sperre "unter Zug nicht drehbar" entfernt, Build 2026-11-28 15:40: frustrierend, wenn man die
	// Wagen nicht zusammendrücken kann; mit der verkürzten festen Kupplung stand sie zudem dauerhaft
	// unter Vorspannung und blieb gesperrt.)

	// -------------------------------------------------
	// Kupplung sofort beim Kuppeln mit Schonzeit erfassen
	// -------------------------------------------------
	[HarmonyPatch]
	internal static class Coupler_CoupleTo_Patch
	{
		private static System.Reflection.MethodBase? target;

		[HarmonyPrepare]
		private static bool Prepare()
		{
			target = AccessTools.Method(typeof(Coupler), "CoupleTo");
			if (target == null)
				ModLog.Warn("Coupler.CoupleTo not found - coupling grace period starts with the next check (max 0.25 s later)");
			return target != null;
		}

		[HarmonyTargetMethod]
		private static System.Reflection.MethodBase TargetMethod() => target!;

		private static void Postfix(Coupler __instance)
		{
			try { CouplerStress.OnCoupled(__instance); }
			catch (System.Exception ex) { ModLog.Warn($"Coupling grace: {ex.Message}"); }
		}
	}

	// -------------------------------------------------
	// Kette lose drehen (entgleiste Wagen) – über die Spindel wie ein Spieler
	// -------------------------------------------------
	internal static class ChainLoosening
	{
		internal static bool Bypass;

		private static System.Reflection.MethodInfo? screw;
		private static bool searched;

		internal static void Loosen(Coupler coupler, Coupler? chainOwner)
		{
			var owner = chainOwner ?? coupler;
			var chain = owner.ChainScript;
			if (chain == null || chain.CurrentState != ChainCouplerInteraction.State.Attached_Tight)
			{
				// Kette hängt evtl. am Nachbarn
				var other = coupler.coupledTo;
				if (other != null && other.ChainScript != null && other.ChainScript.CurrentState == ChainCouplerInteraction.State.Attached_Tight)
					chain = other.ChainScript;
				else
					return;
			}

			if (!searched)
			{
				searched = true;
				screw = AccessTools.Method(typeof(ChainCouplerInteraction), "OnScrewButtonUsed");
				if (screw == null)
					ModLog.Warn("ChainCouplerInteraction.OnScrewButtonUsed not found - derailed couplers only become as sensitive as loose ones");
			}

			if (screw == null)
				return;

			var parameters = screw.GetParameters();
			var args = new object?[parameters.Length];
			for (int i = 0; i < parameters.Length; i++)
				args[i] = parameters[i].HasDefaultValue ? parameters[i].DefaultValue : (parameters[i].ParameterType.IsValueType ? System.Activator.CreateInstance(parameters[i].ParameterType) : null);

			Bypass = true;
			try
			{
				screw.Invoke(chain, args);
				if (ModLog.CouplerOn) ModLog.Coupler($"Chain loosened (derailed) | car={coupler.train?.ID}");
			}
			catch (System.Exception ex)
			{
				ModLog.Warn($"Loosening chain failed: {ex.InnerException?.Message ?? ex.Message}");
			}
			finally
			{
				Bypass = false;
			}
		}
	}

	// -------------------------------------------------
	// DEBUG: Zugverband beim Betreten loggen (nur wenn das Kupplungs-Log an ist)
	// -------------------------------------------------
	[HarmonyPatch(typeof(PlayerManager), "set_Car")]
	internal static class PlayerManager_SetCar_ConsistLog_Patch
	{
		private static void Postfix(TrainCar __0)
		{
			if (!ModLog.CouplerOn || __0 == null)
				return;

			var ts = __0.trainset;
			if (ts == null || ts.cars == null)
				return;

			var sb = new System.Text.StringBuilder();
			int index = 1;

			foreach (var c in ts.cars)
			{
				if (c == null)
					continue;

				string type = c.carLivery != null ? c.carLivery.id : "<unknown>";
				sb.Append($"\n\t#{index++} {type} | {c.ID} | front={c.frontCoupler?.state} | rear={c.rearCoupler?.state}");
			}

			ModLog.Coupler($"Trainset entered ({ts.cars.Count} cars):{sb}");
		}
	}
}
