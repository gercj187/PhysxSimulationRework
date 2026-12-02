using System;
using System.IO;
using System.Reflection;
using UnityModManagerNet;

namespace PhysxSimulationRework
{
	/// <summary>
	/// Schnittstelle zur optionalen PhysxSimulationRework.Multiplayer.dll.
	/// Nur einfache Typen, damit die Haupt-DLL nie von MultiplayerAPI abhängt.
	/// </summary>
	public interface IPsrNetBridge
	{
		/// <summary>True, solange eine Multiplayer-Sitzung (Host oder Client) läuft.</summary>
		bool IsActive { get; }

		/// <summary>True beim Host (und in Einzelspieler-Sitzungen der Multiplayer-Mod).</summary>
		bool IsHost { get; }

		void SendSettings(string settingsXml);
		void SendChainState(string carGuid, int flags);
		void SendChainSnapshot(string data);

		/// <summary>Bremswerte geänderter Wagen an alle (Host), siehe <see cref="BrakeSync"/>.</summary>
		void SendBrakeStates(string data);

		/// <summary>Abgerissene Drehgestelle eines Wagens an alle (Host): Bitmaske der Drehgestelle.</summary>
		void SendBogieTear(string carGuid, int mask);

		/// <summary>Abgerissene Puffer eines Wagens an alle (Host): Bitmaske, 0 = repariert.</summary>
		void SendBufferTear(string carGuid, int mask);
	}

	/// <summary>
	/// Multiplayer-Logik der Haupt-DLL. Ohne Multiplayer: immer Autorität (Einzelspieler).
	/// Mit Multiplayer: nur der Host rechnet Kupplungsbruch, Schaden, Entgleisung und Pufferkräfte.
	/// Entgleisungen, Kuppeln/Entkuppeln und Wagenzustand verteilt die Multiplayer-Mod selbst;
	/// diese Mod sendet ihre Einstellungen, den Zustand der gebrochenen Ketten und die komplette Bremsluft
	/// aller Wagen (<see cref="BrakeSync"/>: Clients rechnen die Bremse nicht selbst, auch Störungen kommen vom Host).
	/// </summary>
	public static class Net
	{
		private const string MultiplayerDllName = "PhysxSimulationRework.Multiplayer.dll";
		private const string MultiplayerEntryType = "PhysxSimulationRework.Multiplayer.Entry";

		private static IPsrNetBridge? bridge;
		private static bool loadAttempted;

		/// <summary>Vom Host empfangene Einstellungen (nur bei Clients gesetzt).</summary>
		public static Settings? HostSettings { get; private set; }

		public static bool IsSessionActive => bridge != null && bridge.IsActive;

		/// <summary>Client in einer fremden Sitzung: rechnet nichts Spielrelevantes selbst.</summary>
		public static bool IsClient => bridge != null && bridge.IsActive && !bridge.IsHost;

		/// <summary>Host oder Einzelspieler.</summary>
		public static bool IsAuthority => !IsClient;

		// -------------------------------------------------
		// Laden der Multiplayer-DLL (nur wenn die Multiplayer-Mod aktiv ist)
		// -------------------------------------------------
		internal static void TryInit()
		{
			if (loadAttempted)
				return;

			loadAttempted = true;

			var mp = UnityModManager.FindMod("Multiplayer");
			bool available = mp != null && mp.Enabled;

			ModLog.Info($"Multiplayer available: {available}");

			if (!available || Main.Mod == null)
				return;

			try
			{
				string path = Path.Combine(Main.Mod.Path, MultiplayerDllName);

				if (!File.Exists(path))
				{
					ModLog.Warn($"{MultiplayerDllName} not found - multiplayer sync disabled");
					return;
				}

				var asm = Assembly.LoadFrom(path);
				var init = asm.GetType(MultiplayerEntryType)?.GetMethod("Init", BindingFlags.Public | BindingFlags.Static);

				if (init == null)
				{
					ModLog.Error($"{MultiplayerEntryType}.Init not found");
					return;
				}

				init.Invoke(null, null);
			}
			catch (Exception ex)
			{
				ModLog.Error($"Loading {MultiplayerDllName} failed: {ex}");
			}
		}

		/// <summary>Wird von der Multiplayer-DLL aufgerufen.</summary>
		public static void Register(IPsrNetBridge impl)
		{
			bridge = impl;
			ModLog.Info("Multiplayer bridge registered");
		}

		// -------------------------------------------------
		// Ausgehend (nur Host)
		// -------------------------------------------------
		internal static bool CanSendAsHost => bridge != null && bridge.IsActive && bridge.IsHost;

		internal static void BroadcastSettings()
		{
			if (!CanSendAsHost)
				return;

			try { bridge!.SendSettings(CurrentSettingsXml()); }
			catch (Exception ex) { ModLog.Error($"SendSettings failed: {ex}"); }
		}

		private static bool brakeSendFailed;

		internal static void BroadcastBrakeStates(string data)
		{
			if (!CanSendAsHost)
				return;

			try { bridge!.SendBrakeStates(data); }
			catch (Exception ex)
			{
				if (!brakeSendFailed)
					ModLog.Error($"SendBrakeStates failed (further errors suppressed): {ex}");
				brakeSendFailed = true;
			}
		}

		internal static void BroadcastBogieTear(string carGuid, int mask)
		{
			if (!CanSendAsHost)
				return;

			try { bridge!.SendBogieTear(carGuid, mask); }
			catch (Exception ex) { ModLog.Error($"SendBogieTear failed: {ex}"); }
		}

		internal static void BroadcastBufferTear(string carGuid, int mask)
		{
			if (!CanSendAsHost)
				return;

			try { bridge!.SendBufferTear(carGuid, mask); }
			catch (Exception ex) { ModLog.Error($"SendBufferTear failed: {ex}"); }
		}

		internal static void BroadcastChainState(string carGuid, int flags)
		{
			if (!CanSendAsHost)
				return;

			try { bridge!.SendChainState(carGuid, flags); }
			catch (Exception ex) { ModLog.Error($"SendChainState failed: {ex}"); }
		}

		// -------------------------------------------------
		// Abfragen der Multiplayer-DLL (Host, wenn ein Spieler fertig geladen hat)
		// -------------------------------------------------
		public static string CurrentSettingsXml() => Settings.ToXml(Main.Settings);

		public static string BuildChainSnapshot() => BrokenChains.Serialize();
		
		public static string[] BuildBrakeSnapshot() => BrakeSync.Snapshot();

		public static string BuildBogieSnapshot() => BogieTearOff.Snapshot();

		public static string BuildBufferSnapshot() => BufferTearOff.Snapshot();

		// -------------------------------------------------
		// Eingehend (Client)
		// -------------------------------------------------
		public static void OnHostSettings(string xml)
		{
			if (!IsClient)
				return;

			var s = Settings.FromXml(xml);

			if (s == null)
			{
				ModLog.Error("Received invalid host settings");
				return;
			}

			HostSettings = s;
			ModLog.Info("Host settings received");
		}

		public static void OnChainState(string carGuid, int flags)
		{
			if (!IsClient)
				return;

			BrokenChains.ApplyRemote(carGuid, flags);
		}

		public static void OnBrakeStates(string data)
		{
			if (!IsClient)
				return;

			BrakeSync.ApplyRemote(data);
		}

		public static void OnBogieTear(string carGuid, int mask)
		{
			if (!IsClient)
				return;

			BogieTearOff.ApplyRemote(carGuid, mask);
		}

		public static void OnBogieSnapshot(string data)
		{
			if (!IsClient)
				return;

			BogieTearOff.ApplySnapshot(data);
		}

		public static void OnBufferTear(string carGuid, int mask)
		{
			if (!IsClient)
				return;

			BufferTearOff.ApplyRemote(carGuid, mask);
		}

		public static void OnBufferSnapshot(string data)
		{
			if (!IsClient)
				return;

			BufferTearOff.ApplySnapshot(data);
		}

		public static void OnChainSnapshot(string data)
		{
			if (!IsClient)
				return;

			BrokenChains.ApplySnapshot(data);
		}

		public static void OnSessionEnded()
		{
			HostSettings = null;
			BrakeSync.Clear();
		}
	}
}
