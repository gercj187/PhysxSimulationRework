using System;
using System.Collections;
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
	/// Ein einziges MonoBehaviour taktet alle Features in festen Intervallen.
	/// Statt hunderter Patches pro Wagen und Physik-Tick laufen hier wenige
	/// Schleifen über die zentrale Wagenliste.
	/// </summary>
	// LateUpdate als Letztes, damit das Defekt-Wackeln nach allen Spiel-Skripten angewendet wird
	[DefaultExecutionOrder(32000)]
	internal sealed class Runner : MonoBehaviour
	{
		private static Runner? instance;

		private bool worldWasLoaded;

		// einmal angelegte Delegates (sonst pro Frame neue Objekte für den Garbage Collector)
		private static readonly Action damageUpdate = DamageEffects.Update;
		private static readonly Action damageLateUpdate = DamageEffects.LateUpdate;
		private static readonly Action bufferFixedTick = BufferSprings.FixedTick;
		private static readonly Action bufferRefresh = BufferSprings.RefreshPairs;
		private static readonly Action couplerTick = CouplerStress.Tick;
		private static readonly Action chainTick = BrokenChains.Tick;
		private static readonly Action resolveBreaks = CouplerStress.ResolveBreaks;
		private static readonly Action cockGuard = CockGuard.Update;
		private static readonly Action looseGapTick = BufferShortening.Tick;
		private static readonly Action tightGapTick = TightCouplingGap.Tick;
		private static readonly Action tightChainTick = TightChainVisual.Tick;
		private static readonly Action compressorDelayTick = CompressorStartDelay.Tick;
		private static readonly Action beaconTick = TurntableBeacon.Tick;
		private static readonly Action tractionTick = BrakeModelBridge.Tick;
		private static readonly Action brakeSyncTick = BrakeSync.Tick;
		private static readonly Action derailFrictionTick = DerailFriction.Tick;
		private static readonly Action derailFrictionFixed = DerailFriction.FixedTick;
		private static readonly Action bogieTearTick = BogieTearOff.Tick;
		private static readonly Action bufferTearTick = BufferTearOff.Tick;

		private float couplerTimer;
		private float chainTimer;
		private float wheelTimer;
		private float derailTimer;
		private float bufferPairTimer;
		private float tractionTimer;

		private const float COUPLER_INTERVAL = 0.25f;
		private const float CHAIN_INTERVAL = 0.5f;
		private const float WHEEL_INTERVAL = 0.5f;
		private const float DERAIL_INTERVAL = 1f;
		private const float BUFFER_PAIR_INTERVAL = 0.5f;
		private const float TRACTION_INTERVAL = 0.2f;

		public static void EnsureExists()
		{
			if (instance != null)
				return;

			var go = new GameObject("PhysxSimulationRework_Runner");
			DontDestroyOnLoad(go);
			instance = go.AddComponent<Runner>();
			overlay = go.AddComponent<BrakeOverlay>();
			go.AddComponent<PhysxSimulationRework.BrakeModel.Sim.HandBrakeHold>();   // gehört zum übernommenen Bremsmodell
			overlay.enabled = false;
		}

		private static BrakeOverlay? overlay;

		public static void DestroyInstance()
		{
			if (instance != null)
				Destroy(instance.gameObject);

			instance = null;
		}

		private static bool WorldReady => WorldStreamingInit.IsLoaded;

		private static readonly WaitForEndOfFrame endOfFrame = new WaitForEndOfFrame();
		private static readonly Action damageEndOfFrame = DamageEffects.EndOfFrame;

		private void Start() => StartCoroutine(EndOfFrameLoop());

		// Nach dem Rendern: Defekt-Wackeln zurücknehmen, damit Physik, IK und Bedienelemente im
		// nächsten Frame wieder von der echten Stellung ausgehen (kein Aufschaukeln).
		private IEnumerator EndOfFrameLoop()
		{
			while (true)
			{
				yield return endOfFrame;
				if (Main.Enabled)
					Safe(damageEndOfFrame, "DamageEffects.EndOfFrame");
			}
		}

		private void Update()
		{
			// Debug-Overlay der Bremse (lokale Einstellung, auch für Clients)
			if (overlay != null)
			{
				bool want = Main.Enabled && Main.Settings.showBrakeOverlay;
				if (overlay.enabled != want)
					overlay.enabled = want;
			}

			if (!Main.Enabled)
				return;

			bool loaded = WorldReady;

			if (loaded != worldWasLoaded)
			{
				worldWasLoaded = loaded;
				Safe(loaded ? (Action)OnWorldLoaded : OnWorldUnloaded, "world state change");
			}

			if (!loaded)
				return;

			Safe(brakeSyncTick, "BrakeSync");
			Safe(derailFrictionTick, "DerailFriction");
			Safe(bogieTearTick, "BogieTearOff");
			Safe(bufferTearTick, "BufferTearOff");

			float dt = Time.deltaTime;

			couplerTimer += dt;
			if (couplerTimer >= COUPLER_INTERVAL)
			{
				couplerTimer = 0f;
				Safe(couplerTick, "CouplerStress");
				Safe(looseGapTick, "BufferShortening");
				Safe(tightGapTick, "TightCouplingGap");
				Safe(tightChainTick, "TightChainVisual");
				Safe(compressorDelayTick, "CompressorStartDelay");
				Safe(beaconTick, "TurntableBeacon");
			}

			chainTimer += dt;
			if (chainTimer >= CHAIN_INTERVAL)
			{
				chainTimer = 0f;
				Safe(chainTick, "BrokenChains");
			}

			wheelTimer += dt;
			if (wheelTimer >= WHEEL_INTERVAL)
			{
				float elapsed = wheelTimer;
				wheelTimer = 0f;
				Safe(() => WheelDamage.Tick(elapsed), "WheelDamage");
			}

			derailTimer += dt;
			if (derailTimer >= DERAIL_INTERVAL)
			{
				float elapsed = derailTimer;
				derailTimer = 0f;
				Safe(() => DerailRisk.Tick(elapsed), "DerailRisk");
			}

			tractionTimer += dt;
			if (tractionTimer >= TRACTION_INTERVAL)
			{
				tractionTimer = 0f;
				Safe(tractionTick, "BrakeModelBridge");
			}

			bufferPairTimer += dt;
			if (bufferPairTimer >= BUFFER_PAIR_INTERVAL)
			{
				bufferPairTimer = 0f;
				Safe(bufferRefresh, "BufferSprings.RefreshPairs");
			}

			Safe(resolveBreaks, "CouplerStress.ResolveBreaks");
			Safe(cockGuard, "CockGuard");
			Safe(damageUpdate, "DamageEffects");
		}

		private void LateUpdate()
		{
			if (!Main.Enabled || !worldWasLoaded)
				return;

			Safe(damageLateUpdate, "DamageEffects.LateUpdate");
		}

		private void FixedUpdate()
		{
			if (!Main.Enabled || !worldWasLoaded)
				return;

			Safe(bufferFixedTick, "BufferSprings");
			Safe(derailFrictionFixed, "DerailFriction.Fixed");
		}

		private static void OnWorldLoaded()
		{
			Cars.Invalidate();

			if (Net.IsAuthority)
				BrokenChains.LoadFromSave();
		}

		private static void OnWorldUnloaded()
		{
			BrokenChains.Clear();
			CouplerStress.Clear();
			BufferSprings.Clear();
			DamageEffects.Clear();
			DerailRisk.Clear();
			WheelDamage.Clear();
			CockGuard.Clear();
			BufferShortening.Clear();
			TightCouplingGap.Clear();
			TightChainVisual.Clear();
			CompressorStartDelay.Clear();
			TurntableBeacon.Clear();
			BrakeFaults.Clear();
			BrakeSync.Clear();
			DerailFriction.Clear();
			BogieTearOff.Clear();
			BufferTearOff.Clear();
			BrakeReleaseSecond.Clear();
			Net.OnSessionEnded();
		}

		// Ein Fehler in einem Feature darf die anderen nicht stoppen, wird aber nur
		// einmal pro Feature geloggt (kein Log-Spam).
		private static readonly System.Collections.Generic.HashSet<string> reported =
			new System.Collections.Generic.HashSet<string>();

		private static void Safe(Action action, string name)
		{
			try
			{
				action();
			}
			catch (Exception ex)
			{
				if (reported.Add(name))
					ModLog.Error($"{name} failed (further errors suppressed): {ex}");
			}
		}

		private void OnDestroy()
		{
			if (instance == this)
			{
				instance = null;
			}
		}
	}
}
