using System;
using System.Linq.Expressions;
using System.Reflection;
using HarmonyLib;

namespace PhysxSimulationRework
{
	/// <summary>
	/// Asymmetrisches Entlüften: Ist der eigene Luftabsperrhahn offen und der des
	/// gekuppelten Nachbarn geschlossen, entweicht die Luft über die Entlüftung des
	/// geschlossenen Hahns.
	///
	/// HoseAndCock ist zur Kompilierzeit nicht referenzierbar → Typ per Namen suchen.
	/// Zugriff auf connectedTo/cockOpen in drei Stufen, jeweils mit Rückfall:
	///   1. einmal kompilierter Zugriff (schnell)
	///   2. normale Reflection
	///   3. "dynamic" wie in der alten Version
	/// Beim Laden steht im Log, ob der Patch aktiv ist und welcher Weg genutzt wird.
	/// </summary>
	[HarmonyPatch]
	internal static class BrakePipeVenting
	{
		private const string HoseTypeName = "DV.Simulation.Brake.HoseAndCock";

		private static MethodBase? target;
		private static Member? connectedTo;
		private static Member? cockOpen;

		private static bool firstCallLogged;
		private static readonly System.Collections.Generic.HashSet<int> loggedHoses = new System.Collections.Generic.HashSet<int>();

		/// <summary>Ein Feld oder eine Property mit gestuftem Zugriff.</summary>
		private sealed class Member
		{
			private readonly string name;
			private readonly FieldInfo? field;
			private readonly PropertyInfo? property;
			private Func<object, object?>? compiled;
			private bool reflectionFailed;

			public string Mode => compiled != null ? "compiled" : !reflectionFailed && (field != null || property != null) ? "reflection" : "dynamic";

			public Member(Type type, string name)
			{
				this.name = name;
				field = AccessTools.Field(type, name);
				property = field == null ? AccessTools.Property(type, name) : null;

				MemberInfo? m = (MemberInfo?)field ?? property;
				if (m == null)
					return;

				try
				{
					var p = Expression.Parameter(typeof(object), "h");
					Expression access = Expression.MakeMemberAccess(Expression.Convert(p, type), m);
					access = Expression.Convert(access, typeof(object));
					compiled = Expression.Lambda<Func<object, object?>>(access, p).Compile();
				}
				catch (Exception ex)
				{
					ModLog.Warn($"HoseAndCock.{name}: compiled accessor unavailable ({ex.Message}), using reflection");
					compiled = null;
				}
			}

			public object? Get(object instance)
			{
				if (compiled != null)
				{
					try { return compiled(instance); }
					catch (Exception ex)
					{
						ModLog.Warn($"HoseAndCock.{name}: compiled accessor failed ({ex.Message}), switching to reflection");
						compiled = null;
					}
				}

				if (!reflectionFailed && (field != null || property != null))
				{
					try { return field != null ? field.GetValue(instance) : property!.GetValue(instance, null); }
					catch (Exception ex)
					{
						ModLog.Warn($"HoseAndCock.{name}: reflection failed ({ex.Message}), switching to dynamic");
						reflectionFailed = true;
					}
				}

				return GetDynamic(instance, name);
			}

			private static object? GetDynamic(object instance, string memberName)
			{
				dynamic d = instance;
				return memberName == "connectedTo" ? (object?)d.connectedTo : (object?)d.cockOpen;
			}
		}

		[HarmonyPrepare]
		private static bool Prepare()
		{
			if (target != null)
				return true;

			var hoseType = AccessTools.TypeByName(HoseTypeName);
			if (hoseType == null)
			{
				ModLog.Error($"Asymmetric venting: {HoseTypeName} not found - feature disabled");
				return false;
			}

			target = AccessTools.PropertyGetter(hoseType, "IsOpenToAtmosphere")
				?? AccessTools.Method(hoseType, "get_IsOpenToAtmosphere");

			if (target == null)
			{
				ModLog.Error("Asymmetric venting: HoseAndCock.IsOpenToAtmosphere not found - feature disabled");
				return false;
			}

			connectedTo = new Member(hoseType, "connectedTo");
			cockOpen = new Member(hoseType, "cockOpen");

			ModLog.Info($"Asymmetric venting patch active (connectedTo: {connectedTo.Mode}, cockOpen: {cockOpen.Mode})");
			return true;
		}

		[HarmonyTargetMethod]
		private static MethodBase TargetMethod() => target!;

		private static void Postfix(object __instance, ref bool __result)
		{
			if (__instance == null || !Main.Active.enableAsymmetricCockVenting)
				return;

			if (!firstCallLogged && ModLog.BrakepipeOn)
			{
				firstCallLogged = true;
				ModLog.Brakepipe("IsOpenToAtmosphere postfix is being called");
			}

			if (__result)
				return;

			var other = connectedTo!.Get(__instance);
			if (other == null)
				return;

			bool thisOpen = cockOpen!.Get(__instance) is bool a && a;
			bool otherOpen = cockOpen.Get(other) is bool b && b;

			// eigener Hahn offen, Nachbar geschlossen -> Luft entweicht über dessen Entlüftung
			if (thisOpen && !otherOpen)
			{
				__result = true;

				// pro Schlauch nur einmal loggen (der Getter läuft jeden Tick)
				if (ModLog.BrakepipeOn && loggedHoses.Add(__instance.GetHashCode()))
					ModLog.Brakepipe($"Venting: own cock open, neighbour cock closed ({__instance})");
			}
		}
	}
}
