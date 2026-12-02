using System;
using MPAPI;
using MPAPI.Interfaces;
using MPAPI.Interfaces.Packets;
using MPAPI.Types;
using UnityEngine;

namespace PhysxSimulationRework.Multiplayer
{
	// -------------------------------------------------
	// Pakete (LiteNetLib serialisiert öffentliche Properties automatisch)
	// -------------------------------------------------
	public class PsrSettingsPacket : IPacket
	{
		public string Xml { get; set; } = "";
	}

	public class PsrChainStatePacket : IPacket
	{
		public string CarGuid { get; set; } = "";
		public int Flags { get; set; }
	}

	public class PsrChainSnapshotPacket : IPacket
	{
		public string Data { get; set; } = "";
	}

	/// <summary>Abgerissene Drehgestelle eines Wagens (Host → Clients), Bitmaske.</summary>
	public class PsrBogieTearPacket : IPacket
	{
		public string CarGuid { get; set; } = "";
		public int Mask { get; set; }
	}

	/// <summary>Abgerissene Puffer eines Wagens (Host → Clients), Bitmaske, 0 = repariert.</summary>
	public class PsrBufferTearPacket : IPacket
	{
		public string CarGuid { get; set; } = "";
		public int Mask { get; set; }
	}

	/// <summary>Alle abgerissenen Puffer für neu beigetretene Spieler: "guid:mask|…".</summary>
	public class PsrBufferSnapshotPacket : IPacket
	{
		public string Data { get; set; } = "";
	}

	/// <summary>Alle abgerissenen Drehgestelle für neu beigetretene Spieler: "guid:mask|…".</summary>
	public class PsrBogieSnapshotPacket : IPacket
	{
		public string Data { get; set; } = "";
	}

	/// <summary>Bremswerte geänderter Wagen (Host → Clients), alle 0,1 s.</summary>
	public class PsrBrakeStatePacket : IPacket
	{
		public string Data { get; set; } = "";
	}

	/// <summary>
	/// Wird von der Haupt-DLL per Reflection geladen, sobald die Multiplayer-Mod aktiv ist.
	/// Enthält ausschließlich Transport; alle Logik bleibt in der Haupt-DLL (Net).
	/// </summary>
	public static class Entry
	{
		private static bool initialized;
		private static readonly Bridge bridge = new Bridge();

		public static void Init()
		{
			if (initialized)
				return;

			initialized = true;

			if (!MultiplayerAPI.IsMultiplayerLoaded)
			{
				Debug.Log("[PhysxSimulationRework.Multiplayer] MultiplayerAPI not loaded - staying in singleplayer mode");
				return;
			}

			var modId = Main.Mod != null ? Main.Mod.Info.Id : "PhysxSimulationRework";

			// Mod muss bei Host und allen Clients installiert sein
			MultiplayerAPI.Instance.SetModCompatibility(modId, MultiplayerCompatibility.All);

			Net.Register(bridge);

			MultiplayerAPI.ServerStarted += OnServerStarted;
			MultiplayerAPI.ServerStopped += OnServerStopped;
			MultiplayerAPI.ClientStarted += OnClientStarted;
			MultiplayerAPI.ClientStopped += OnClientStopped;

			// bereits laufende Sitzung übernehmen
			if (MultiplayerAPI.Server != null)
				OnServerStarted(MultiplayerAPI.Server);

			if (MultiplayerAPI.Client != null)
				OnClientStarted(MultiplayerAPI.Client);

			Debug.Log($"[PhysxSimulationRework.Multiplayer] Initialized (API {MultiplayerAPI.LoadedApiVersion}, MP {MultiplayerAPI.MultiplayerVersion})");
		}

		// -------------------------------------------------
		// Server (Host)
		// -------------------------------------------------
		private static void OnServerStarted(IServer server)
		{
			bridge.Server = server;

			// Clients senden diese Pakete nie; Registrierung nur für die Typzuordnung
			server.RegisterPacket<PsrSettingsPacket>((p, sender) => { });
			server.RegisterPacket<PsrChainStatePacket>((p, sender) => { });
			server.RegisterPacket<PsrChainSnapshotPacket>((p, sender) => { });
			server.RegisterPacket<PsrBrakeStatePacket>((p, sender) => { });
			server.RegisterPacket<PsrBogieTearPacket>((p, sender) => { });
			server.RegisterPacket<PsrBogieSnapshotPacket>((p, sender) => { });
			server.RegisterPacket<PsrBufferTearPacket>((p, sender) => { });
			server.RegisterPacket<PsrBufferSnapshotPacket>((p, sender) => { });

			server.OnPlayerReady += OnPlayerReady;
		}

		private static void OnServerStopped()
		{
			if (bridge.Server != null)
				bridge.Server.OnPlayerReady -= OnPlayerReady;

			bridge.Server = null;
		}

		private static void OnPlayerReady(IPlayer player)
		{
			var server = bridge.Server;
			if (server == null || player == null || player.IsHost)
				return;

			try
			{
				server.SendPacketToPlayer(new PsrSettingsPacket { Xml = Net.CurrentSettingsXml() }, player);
				server.SendPacketToPlayer(new PsrChainSnapshotPacket { Data = Net.BuildChainSnapshot() }, player);
				server.SendPacketToPlayer(new PsrBogieSnapshotPacket { Data = Net.BuildBogieSnapshot() }, player);
				server.SendPacketToPlayer(new PsrBufferSnapshotPacket { Data = Net.BuildBufferSnapshot() }, player);
				foreach (var brakes in Net.BuildBrakeSnapshot())
					server.SendPacketToPlayer(new PsrBrakeStatePacket { Data = brakes }, player);
			}
			catch (Exception ex)
			{
				Debug.LogError($"[PhysxSimulationRework.Multiplayer] Initial sync to {player.DisplayName} failed: {ex}");
			}
		}

		// -------------------------------------------------
		// Client (auch der Host hat einen Client – Net ignoriert dort alles)
		// -------------------------------------------------
		private static void OnClientStarted(IClient client)
		{
			bridge.Client = client;

			client.RegisterPacket<PsrSettingsPacket>(p => Net.OnHostSettings(p.Xml));
			client.RegisterPacket<PsrChainStatePacket>(p => Net.OnChainState(p.CarGuid, p.Flags));
			client.RegisterPacket<PsrChainSnapshotPacket>(p => Net.OnChainSnapshot(p.Data));
			client.RegisterPacket<PsrBrakeStatePacket>(p => Net.OnBrakeStates(p.Data));
			client.RegisterPacket<PsrBogieTearPacket>(p => Net.OnBogieTear(p.CarGuid, p.Mask));
			client.RegisterPacket<PsrBogieSnapshotPacket>(p => Net.OnBogieSnapshot(p.Data));
			client.RegisterPacket<PsrBufferTearPacket>(p => Net.OnBufferTear(p.CarGuid, p.Mask));
			client.RegisterPacket<PsrBufferSnapshotPacket>(p => Net.OnBufferSnapshot(p.Data));
		}

		private static void OnClientStopped()
		{
			bridge.Client = null;
			Net.OnSessionEnded();
		}
	}

	internal sealed class Bridge : IPsrNetBridge
	{
		public IServer? Server;
		public IClient? Client;

		public bool IsActive
		{
			get
			{
				var api = MultiplayerAPI.Instance;
				return api != null && api.IsConnected;
			}
		}

		public bool IsHost
		{
			get
			{
				var api = MultiplayerAPI.Instance;
				return api == null || api.IsHost;
			}
		}

		public void SendSettings(string settingsXml)
		{
			Server?.SendPacketToAll(new PsrSettingsPacket { Xml = settingsXml }, true, excludeSelf: true);
		}

		public void SendChainState(string carGuid, int flags)
		{
			Server?.SendPacketToAll(new PsrChainStatePacket { CarGuid = carGuid, Flags = flags }, true, excludeSelf: true);
		}

		public void SendChainSnapshot(string data)
		{
			Server?.SendPacketToAll(new PsrChainSnapshotPacket { Data = data }, true, excludeSelf: true);
		}

		public void SendBogieTear(string carGuid, int mask)
		{
			Server?.SendPacketToAll(new PsrBogieTearPacket { CarGuid = carGuid, Mask = mask }, true, excludeSelf: true);
		}

		public void SendBufferTear(string carGuid, int mask)
		{
			Server?.SendPacketToAll(new PsrBufferTearPacket { CarGuid = carGuid, Mask = mask }, true, excludeSelf: true);
		}

		public void SendBrakeStates(string data)
		{
			Server?.SendPacketToAll(new PsrBrakeStatePacket { Data = data }, true, excludeSelf: true);
		}
	}
}
