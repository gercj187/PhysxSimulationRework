using System;
using System.IO;
using System.Xml.Serialization;
using UnityModManagerNet;

namespace PhysxSimulationRework
{
	public enum TurntableWarningSound
	{
		DashWarningBell,
		TrainBell_DH4
	}

	public enum DamageScalingMode
	{
		Half,     // x0.5
		Normal,   // x1
		High      // x1.5
	}

	/// <summary>
	/// Nur Daten. Die Oberfläche steht in SettingsGui.cs.
	/// Feldnamen und XML-Wurzel der alten Version bleiben gleich, damit vorhandene
	/// Settings.xml weiter gelten.
	/// </summary>
	[XmlRoot("PhysxSimulationReworkSettings")]
	public class Settings : UnityModManager.ModSettings
	{
		// TURNTABLE
		public bool enableTurntableTweaks = true;
		public bool enablePushToDetect = false;
		public float turntableRotationSpeedMultiplier = 0.5f;
		public float snapAngleToleranceDeg = 20.0f;
		public TurntableWarningSound turntableWarningSound = TurntableWarningSound.DashWarningBell;
		/// <summary>Gelbe Rundumleuchte über der Brücke, solange die Drehscheibe selbst fährt.</summary>
		public bool turntableBeacon = true;

		// BRAKE PIPE
		public bool enableAsymmetricCockVenting = true;

		/// <summary>Bremsstörungen am Steuerventil abhängig vom Wagenschaden.</summary>
		public bool enableBrakeFaults = false;
		/// <summary>Störungschance je 10 % Schaden bei Zustand 100–50 % (Prozent).</summary>
		public float faultChanceHigh = 1f;
		/// <summary>Störungschance je 10 % Schaden bei Zustand unter 50 % (Prozent).</summary>
		public float faultChanceLow = 10f;
		/// <summary>Anteile der Störungsarten (Prozent, 0 = aus).</summary>
		public float faultWeightApply = 20f;
		public float faultWeightRelease = 20f;
		public float faultWeightDelay = 20f;
		public float faultWeightPressure = 20f;
		public float faultWeightSelfVent = 20f;

		// AIR BRAKE SIMULATION (neu)
		public bool enableAirBrakeSim = true;
		/// <summary>Durchschlaggeschwindigkeit in m/s.</summary>
		public float brakeSignalSpeed = 250f;
		/// <summary>Durchlässigkeit der Leitung (x1 = Standard); höher = lange Züge füllen schneller.</summary>
		public float brakeFillFactor = 1f;
		/// <summary>Lösezeit des Bremszylinders (Vollbremsung → fast leer) für alle Wagen, s.</summary>
		public float brakeReleaseSeconds = 20f;

		// TRACTION CUT (neu)
		public bool enableTractionCut = true;
		/// <summary>Überdruck der Hauptluftleitung in bar, unter dem keine Leistung mehr gegeben werden kann.</summary>
		public float tractionCutBelowBar = 3.0f;

		// COUPLER FAILURE
		public bool enableCouplerFailure = true;
		public bool enableStressCouplerBodyDamage = true;
		public float customBreakForce = 750000f;

		// BROKEN CHAINS (neu)
		public bool enableBrokenChains = true;
		/// <summary>Bei Kupplungsbruch können Puffer an beiden Wagen abreißen.</summary>
		public bool enableBufferTearOff = true;
		/// <summary>Zustandsverbesserung in Prozentpunkten, ab der Ketten als repariert gelten.</summary>
		public float chainRepairThreshold = 0.5f;

		// BUFFER SPRINGS (neu)
		public bool enableBufferSprings = true;
		// Feste Werte (nicht mehr einstellbar, werden nicht gespeichert)
		public float bufferPreloadKN => 3f;
		public float bufferStiffnessKNm => 80f;
		public float bufferDampingKNsm => 100f;
		public float bufferMaxForceKN => 60f;
		/// <summary>Um so viel wird die ganz ausgefahrene Stellung jedes Puffers nach innen verschoben (cm).</summary>
		public float bufferShortenCm => 6f;

		// DYNAMIC DERAIL RISK
		public bool enableDynamicDerailRisk = true;
		/// <summary>Entgleiste Wagen werden vom Boden abgebremst und bleiben stecken.</summary>
		public bool enableDerailFriction = true;
		/// <summary>Drehgestelle können bei schnellen Entgleisungen abreißen.</summary>
		public bool enableBogieTearOff = true;
		/// <summary>Ab dieser Stoßkraft (kN) kann ein Drehgestell eines entgleisten Wagens abreißen.</summary>
		public float bogieTearForceKN = 3000f;
		public float baseSafeSpeed = 10f;
		public float derailInterval = 10f;
		public DamageScalingMode damageScaling = DamageScalingMode.Normal;
		public float riskIncreasePerHit = 1f;
		public float riskDecreaseOnFail = 0.25f;
		public float riskThreshold = 3f;

		// WHEEL DAMAGE
		public bool enableWheelDamage = true;
		public bool enableBrakeOverheatDamage = true;
		public float overheatBaseDamage = 1f;
		public bool enableWheelslideDamage = true;
		public float wheelslideBaseDamage = 1f;

		// DAMAGE EFFECTS (neu: eigener Schalter für den Ton, Wackeln)
		public bool enableFlatspotSound = true;
		public bool enableDamageWobble = true;
		/// <summary>Schaden in %, ab dem ein Wagen überhaupt wackelt (darunter aus).</summary>
		// Feste Werte (nicht mehr einstellbar, werden nicht gespeichert)
		public float wobbleStartDamage => 5f;
		// Maximalwerte bei 100 % Schaden und voller Geschwindigkeit, skaliert linear mit dem Schaden
		/// <summary>Wippen (rot): Weg auf/ab an den Wagenenden in cm.</summary>
		public float wobblePitchCm => 3f;
		/// <summary>Kippen (blau): Winkel seitlich in Grad.</summary>
		public float wobbleRollDeg => 5f;
		/// <summary>Schwingen (grün): Weg links/rechts an den Wagenenden in cm.</summary>
		public float wobbleYawCm => 5f;

		// DEBUG (lokal, wird nicht vom Host übernommen)
		/// <summary>Hauptschalter unten rechts: blendet den Debug-Bereich ein.</summary>
		public bool showDebug = false;
		/// <summary>Brems-Overlay (Entwicklerwerkzeug): aus, nicht mehr in den Einstellungen.</summary>
		public bool showBrakeOverlay => false;
		public bool enableDerailDebug = false;
		public bool enableTurntableLog = false;
		public bool enableBrakepipeLog = false;
		public bool enableDerailLog = false;
		public bool enableWheelLog = false;
		public bool enableRiskLog = false;
		public bool enableCouplerLog = false;

		public override void Save(UnityModManager.ModEntry modEntry)
		{
			Save(this, modEntry);
			Net.BroadcastSettings();
		}

		// -------------------------------------------------
		// Multiplayer: Host-Einstellungen als XML übertragen
		// -------------------------------------------------
		private static XmlSerializer? serializer;
		private static XmlSerializer Serializer => serializer ??= new XmlSerializer(typeof(Settings));

		internal static string ToXml(Settings s)
		{
			using (var sw = new StringWriter())
			{
				Serializer.Serialize(sw, s);
				return sw.ToString();
			}
		}

		internal static Settings? FromXml(string xml)
		{
			if (string.IsNullOrEmpty(xml))
				return null;

			try
			{
				using (var sr = new StringReader(xml))
					return Serializer.Deserialize(sr) as Settings;
			}
			catch (Exception ex)
			{
				ModLog.Error($"Settings.FromXml failed: {ex.Message}");
				return null;
			}
		}
	}
}
