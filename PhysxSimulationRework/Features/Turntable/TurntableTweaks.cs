using System;
using System.Collections.Generic;
using System.Reflection;
using DV.Utils;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Audio;
using DV;
using DV.CabControls;
using DV.Damage;
using DV.Simulation.Brake;
using DV.Simulation.Cars;
using DV.VFX;
using DV.Wheels;

namespace PhysxSimulationRework
{
	[HarmonyPatch]
	internal static class TurntableTweaks
	{
		// -----------------------------
		// FieldRefs (private Felder)
		// -----------------------------
		private static readonly AccessTools.FieldRef<TurntableController, LeverBase> _leverControl =
			AccessTools.FieldRefAccess<TurntableController, LeverBase>("leverControl");

		private static readonly AccessTools.FieldRef<TurntableController, bool> _snappingAngleSet =
			AccessTools.FieldRefAccess<TurntableController, bool>("snappingAngleSet");

		private static readonly AccessTools.FieldRef<TurntableController, float> _snappingAngle =
			AccessTools.FieldRefAccess<TurntableController, float>("snappingAngle");

		private static readonly AccessTools.FieldRef<TurntableController, float> _snappingDirection =
			AccessTools.FieldRefAccess<TurntableController, float>("snappingDirection");

		private static readonly AccessTools.FieldRef<TurntableController, bool> _playTrackConnectedSound =
			AccessTools.FieldRefAccess<TurntableController, bool>("playTrackConnectedSound");

		private static readonly AccessTools.FieldRef<TurntableController, float> _rotationSoundIntensity =
			AccessTools.FieldRefAccess<TurntableController, float>("rotationSoundIntensity");

		private static readonly AccessTools.FieldRef<TurntableController, float> _pushingPositiveDirectionValue =
			AccessTools.FieldRefAccess<TurntableController, float>("pushingPositiveDirectionValue");

		private static readonly AccessTools.FieldRef<TurntableController, float> _pushingNegativeDirectionValue =
			AccessTools.FieldRefAccess<TurntableController, float>("pushingNegativeDirectionValue");

		// NEU: Delegate statt MethodInfo.Invoke mit new object[] pro Tick
		private static readonly Action<TurntableController, float>? _updateSnappingRangeSound = CreateSnapSoundDelegate();

		private static Action<TurntableController, float>? CreateSnapSoundDelegate()
		{
			var m = AccessTools.Method(typeof(TurntableController), "UpdateSnappingRangeSound", new[] { typeof(float) });
			if (m == null)
				return null;

			try { return AccessTools.MethodDelegate<Action<TurntableController, float>>(m); }
			catch { return null; }
		}

		private static readonly Dictionary<TurntableController, float> _snapBrakeClamp = new Dictionary<TurntableController, float>();
		private static readonly HashSet<TurntableController> _lastWasPush = new HashSet<TurntableController>();
		private static readonly Dictionary<TurntableController, float> _origSpeedMult = new Dictionary<TurntableController, float>();
		private static readonly Dictionary<TurntableController, int> _lastDriveDir = new Dictionary<TurntableController, int>();
		private static readonly Dictionary<TurntableController, float> _lastAngle = new Dictionary<TurntableController, float>();

		// -----------------------------
		// Turntable Bell Sound
		// -----------------------------
		private static readonly Dictionary<TurntableController, float> _nextBellTime = new Dictionary<TurntableController, float>();
		private static readonly Dictionary<TurntableController, AudioSource> _bellSources = new Dictionary<TurntableController, AudioSource>();
		private static AudioClip? _bellClip;
		private static AudioMixerGroup? _bellMixer;
		private static bool _bellLoadAttempted;
		private static bool _usingBellFallback;

		private static TurntableWarningSound EffectiveBell =>
			_usingBellFallback ? TurntableWarningSound.DashWarningBell : Main.Active.turntableWarningSound;

		private static bool IsActuallyMoving(TurntableController tc)
		{
			var tt = tc.turntable;
			if (tt == null)
				return false;

			float current = tt.currentYRotation;
			bool moving = false;

			if (_lastAngle.TryGetValue(tc, out float last))
				moving = Mathf.Abs(TurntableRailTrack.AngleRangeNeg180To180(current - last)) > 0.001f;

			_lastAngle[tc] = current;
			return moving;
		}

		private static void EnsureBellLoaded()
		{
			if (_bellClip != null || _bellLoadAttempted)
				return;

			_bellLoadAttempted = true;

			if (EffectiveBell == TurntableWarningSound.TrainBell_DH4)
			{
				foreach (var src in Resources.FindObjectsOfTypeAll<AudioSource>())
				{
					if (src == null || src.clip == null || src.clip.name != "Train_Bell-DH4_01")
						continue;

					_bellClip = src.clip;
					_bellMixer = src.outputAudioMixerGroup;
					if (ModLog.TurntableOn) ModLog.Turntable("Using DH4 horn from AudioSource");
					return;
				}

				// GEÄNDERT: Fallback nur lokal, die Einstellung des Spielers bleibt unverändert
				if (ModLog.TurntableOn) ModLog.Turntable("DH4 horn not available -> fallback to DashWarning");
				_usingBellFallback = true;
			}

			foreach (var lamp in Resources.FindObjectsOfTypeAll<LampControl>())
			{
				if (lamp == null || lamp.warningAudio == null || lamp.warningAudio.name != "DashWarning_01_Bell")
					continue;

				_bellClip = lamp.warningAudio;
				_bellMixer = lamp.lampAudioMixerGroup;
				if (ModLog.TurntableOn) ModLog.Turntable("Using DashWarning bell (LampControl)");
				return;
			}

			if (ModLog.TurntableOn) ModLog.Turntable("DashWarning bell NOT found");
		}

		private static AudioSource GetOrCreateBellSource(TurntableController tc)
		{
			if (_bellSources.TryGetValue(tc, out var src) && src != null)
				return src;

			var go = new GameObject("TurntableBell_Audio");
			var parent = tc.turntable != null ? tc.turntable.transform : tc.transform;
			go.transform.SetParent(parent, false);

			src = go.AddComponent<AudioSource>();
			src.clip = _bellClip;

			bool isBell = EffectiveBell == TurntableWarningSound.DashWarningBell;

			// GEÄNDERT: volume wird von Unity auf 0..1 begrenzt (3.0 hatte keine Wirkung).
			// Lauter/weiter hörbar wird die Glocke über minDistance.
			src.volume = 1f;
			src.pitch = 1f;
			src.spatialBlend = 1f;
			src.minDistance = isBell ? 8f : 1f;
			src.maxDistance = isBell ? 80f : 150f;
			src.rolloffMode = AudioRolloffMode.Logarithmic;

			var audioManager = SingletonBehaviour<AudioManager>.Instance;
			if (audioManager != null && audioManager.railWheelGroup != null)
				src.outputAudioMixerGroup = audioManager.railWheelGroup;
			else if (_bellMixer != null)
				src.outputAudioMixerGroup = _bellMixer;

			src.playOnAwake = false;
			src.loop = false;

			_bellSources[tc] = src;
			return src;
		}

		internal static void NotifyBellSoundChanged()
		{
			_bellClip = null;
			_bellMixer = null;
			_bellLoadAttempted = false;
			_usingBellFallback = false;

			foreach (var src in _bellSources.Values)
			{
				if (src != null)
					UnityEngine.Object.Destroy(src.gameObject);
			}

			_bellSources.Clear();
		}

		private static void PlayBell(TurntableController tc)
		{
			EnsureBellLoaded();

			if (tc == null || _bellClip == null)
				return;

			var src = GetOrCreateBellSource(tc);

			if (src.clip != _bellClip)
				src.clip = _bellClip;

			if (!src.isPlaying)
				src.Play();
		}

		private static void HandleBell(TurntableController tc, Settings settings)
		{
			bool isMoving = IsActuallyMoving(tc);
			bool blockBecausePush = !settings.enablePushToDetect && _lastWasPush.Contains(tc);

			if (!isMoving || blockBecausePush)
			{
				_nextBellTime.Remove(tc);
				return;
			}

			if (!_nextBellTime.TryGetValue(tc, out float next))
				next = 0f;

			if (Time.time >= next)
			{
				PlayBell(tc);
				_nextBellTime[tc] = Time.time + 3f;
			}
		}

		internal static void RestoreAll()
		{
			foreach (var pair in _origSpeedMult)
			{
				if (pair.Key != null)
					pair.Key.speedMultiplier = pair.Value;
			}

			NotifyBellSoundChanged();
		}

		[HarmonyTargetMethod]
		private static MethodBase TargetMethod() => AccessTools.Method(typeof(TurntableController), "FixedUpdate");

		[HarmonyPrefix]
		private static bool FixedUpdate_Prefix(TurntableController __instance)
		{
			if (!__instance.PlayerControlAllowed)
				_rotationSoundIntensity(__instance) = 0f;

			var settings = Main.Active;

			if (!settings.enableTurntableTweaks)
			{
				RestoreSpeedMultiplier(__instance);
				return true;
			}

			CacheAndApplySpeedMultiplier(__instance, settings);

			if (!WorldStreamingInit.IsLoaded)
				return false;

			var turntable = __instance.turntable;
			if (turntable == null)
				return false;

			var lever = _leverControl(__instance);
			if (lever == null)
				return false;

			float value = __instance.PlayerControlAllowed ? lever.Value : 0.5f;

			float pushPos = _pushingPositiveDirectionValue(__instance);
			float pushNeg = _pushingNegativeDirectionValue(__instance);

			float posInput = pushPos != 0f ? pushPos : Mathf.InverseLerp(0.55f, 1f, value);
			if (posInput > 0f)
			{
				Drive(__instance, turntable, settings, +1, posInput, pushPos != 0f);
				return false;
			}

			float negInput = pushNeg != 0f ? pushNeg : Mathf.InverseLerp(0.45f, 0f, value);
			if (negInput > 0f)
			{
				Drive(__instance, turntable, settings, -1, negInput, pushNeg != 0f);
				return false;
			}

			if (!_snappingAngleSet(__instance))
			{
				if (_lastWasPush.Remove(__instance))
				{
					if (!(settings.enablePushToDetect && settings.snapAngleToleranceDeg > 0f))
					{
						_rotationSoundIntensity(__instance) = 0f;
						_snappingAngle(__instance) = -1f;
						_snappingAngleSet(__instance) = true;
						return false;
					}
				}

				int dir = _lastDriveDir.TryGetValue(__instance, out int d) ? d : 0;
				float tolerance = Mathf.Clamp(settings.snapAngleToleranceDeg, 0f, 180f);

				if (tolerance <= 0f)
				{
					_snappingAngle(__instance) = -1f;
					_snappingAngleSet(__instance) = true;
					return false;
				}

				if (TryFindSnappingAngleDirectional(turntable, dir, tolerance, out float foundAngle, out float foundDir))
				{
					_snappingAngle(__instance) = foundAngle;
					_snappingDirection(__instance) = foundDir;
				}
				else
				{
					_snappingAngle(__instance) = -1f;
				}

				_snappingAngleSet(__instance) = true;
				_snapBrakeClamp[__instance] = 1f;
			}

			float snapAngle = _snappingAngle(__instance);
			if (snapAngle < 0f)
				return false;

			float currentY = turntable.currentYRotation;
			float angleA = TurntableRailTrack.AngleRange0To360(currentY + 180f);

			if (!TurntableRailTrack.AnglesEqual(currentY, snapAngle) && !TurntableRailTrack.AnglesEqual(angleA, snapAngle))
			{
				float num6 = TurntableRailTrack.AngleRangeNeg180To180(snapAngle - turntable.targetYRotation);
				float num7 = TurntableRailTrack.AngleRangeNeg180To180(num6 + 180f);
				float f3 = Mathf.Abs(num6) < Mathf.Abs(num7) ? num6 : num7;

				float snapDir = _snappingDirection(__instance);
				float snapMult = Mathf.Max(0.1f, settings.turntableRotationSpeedMultiplier - 0.1f);
				float snapSpeed = 10f * snapMult;
				float remainingDeg = Mathf.Abs(f3);

				float brakeFactor = BrakeFactorFor(remainingDeg);
				if (_snapBrakeClamp.TryGetValue(__instance, out float prev))
					brakeFactor = Mathf.Min(prev, brakeFactor);

				_snapBrakeClamp[__instance] = brakeFactor;

				float maxStep = snapSpeed * brakeFactor * Time.fixedDeltaTime;
				float step = snapDir * Mathf.Min(remainingDeg, maxStep);

				_rotationSoundIntensity(__instance) = Mathf.Max(_rotationSoundIntensity(__instance), 0.25f);

				turntable.targetYRotation = TurntableRailTrack.AngleRange0To360(turntable.targetYRotation + step);
				turntable.RotateToTargetRotation();

				HandleBell(__instance, settings);
			}
			else
			{
				_playTrackConnectedSound(__instance) = true;
				_snappingAngle(__instance) = -1f;
				_rotationSoundIntensity(__instance) = 0f;
				_snapBrakeClamp.Remove(__instance);
			}

			return false;
		}

		private static void Drive(TurntableController tc, TurntableRailTrack turntable, Settings settings, int dir, float input, bool isPush)
		{
			_lastDriveDir[tc] = dir;

			if (isPush) _lastWasPush.Add(tc);
			else _lastWasPush.Remove(tc);

			_rotationSoundIntensity(tc) = input;
			_snappingAngleSet(tc) = false;

			_updateSnappingRangeSound?.Invoke(tc, turntable.ClosestSnappingAngle());

			float degPerSec = dir * input * 12f * tc.speedMultiplier;
			turntable.targetYRotation = TurntableRailTrack.AngleRange0To360(turntable.targetYRotation + degPerSec * Time.fixedDeltaTime);
			turntable.RotateToTargetRotation();

			HandleBell(tc, settings);
		}

		private static float BrakeFactorFor(float remainingDeg)
		{
			if (remainingDeg <= 0.4f) return 0.05f;
			if (remainingDeg <= 0.7f) return 0.15f;
			if (remainingDeg <= 1f) return 0.30f;
			if (remainingDeg <= 1.5f) return 0.40f;
			if (remainingDeg <= 2f) return 0.50f;
			if (remainingDeg <= 3f) return 0.60f;
			if (remainingDeg <= 4f) return 0.70f;
			if (remainingDeg <= 5f) return 0.80f;
			return 1f;
		}

		private static bool TryFindSnappingAngleDirectional(TurntableRailTrack tt, int direction, float toleranceDeg, out float bestAngle, out float bestDir)
		{
			bestAngle = -1f;
			bestDir = 0f;

			if (tt == null || tt.trackEnds == null || tt.trackEnds.Count == 0)
				return false;

			if (direction != 1 && direction != -1)
				return false;

			float front = TurntableRailTrack.AngleRange0To360(tt.currentYRotation);
			float rear = TurntableRailTrack.AngleRange0To360(tt.currentYRotation + 180f);
			float bestDelta = float.MaxValue;
			float found = -1f;

			for (int i = 0; i < tt.trackEnds.Count; i++)
			{
				float teAngle = TurntableRailTrack.AngleRange0To360(tt.trackEnds[i].angle);

				// vordere und hintere (180° versetzte) Seite der Bühne
				for (int side = 0; side < 2; side++)
				{
					float reference = side == 0 ? front : rear;
					float delta = TurntableRailTrack.AngleRange0To360(teAngle - reference);

					if (direction == -1)
						delta = 360f - delta;

					if (delta > 0f && delta <= toleranceDeg && delta < bestDelta)
					{
						bestDelta = delta;
						found = teAngle;
					}
				}
			}

			if (found < 0f)
				return false;

			bestAngle = found;
			bestDir = direction;
			return true;
		}

		private static void CacheAndApplySpeedMultiplier(TurntableController tc, Settings settings)
		{
			if (!_origSpeedMult.TryGetValue(tc, out float original))
			{
				original = tc.speedMultiplier;
				_origSpeedMult[tc] = original;
			}

			tc.speedMultiplier = original * settings.turntableRotationSpeedMultiplier;
		}

		private static void RestoreSpeedMultiplier(TurntableController tc)
		{
			if (tc != null && _origSpeedMult.TryGetValue(tc, out float original))
				tc.speedMultiplier = original;
		}
	}
}
