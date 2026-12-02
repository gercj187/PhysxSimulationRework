using UnityEngine;

namespace PhysxSimulationRework
{
	/// <summary>
	/// Logging. Für heiße Pfade immer zuerst das passende *On-Flag prüfen,
	/// damit der interpolierte String gar nicht erst gebaut wird:
	/// <code>if (ModLog.CouplerOn) ModLog.Coupler($"...");</code>
	/// Die Log-Schalter sind lokal (nicht vom Host vorgegeben).
	/// </summary>
	internal static class ModLog
	{
		private const string MOD = "[PhysxSimulationRework]";

		private static Settings S => Main.Settings;

		internal static bool TurntableOn => S.enableTurntableLog;
		internal static bool BrakepipeOn => S.enableBrakepipeLog;
		internal static bool DerailOn => S.enableDerailLog;
		internal static bool WheelOn => S.enableWheelLog;
		internal static bool RiskOn => S.enableRiskLog;
		internal static bool CouplerOn => S.enableCouplerLog;

		private static void Log(bool enabled, string channel, string msg)
		{
			if (!enabled)
				return;

			Debug.Log($"{MOD}[DEBUG-{channel}] {msg}");
		}

		internal static void Turntable(string msg) => Log(TurntableOn, "Turntable", msg);
		internal static void Brakepipe(string msg) => Log(BrakepipeOn, "Brakepipe", msg);
		internal static void Derail(string msg) => Log(DerailOn, "Derail", msg);
		internal static void Wheel(string msg) => Log(WheelOn, "Wheel", msg);
		internal static void Risk(string msg) => Log(RiskOn, "Risk", msg);
		internal static void Coupler(string msg) => Log(CouplerOn, "Couplers", msg);

		internal static void Info(string msg)
		{
			// immer in die Player.log (dort suchen die Nutzer)
			Debug.Log($"{MOD} {msg}");
		}

		internal static void Warn(string msg)
		{
			// immer in die Player.log (dort suchen die Nutzer)
			Debug.LogWarning($"{MOD} {msg}");
		}

		internal static void Error(string msg)
		{
			// immer in die Player.log (dort suchen die Nutzer)
			Debug.LogError($"{MOD} {msg}");
		}
	}
}
