using System;
using System.Reflection;
using UnityEngine;
using UnityModManagerNet;
using static UnityEngine.GUILayout;

namespace PhysxSimulationRework
{
	/// <summary>
	/// Settings-Menü. Regeln (wie LongerLoadingDelay/CareerRework):
	/// • keine dauerhaften Hinweistexte, Erklärungen nur im "?"-Tooltip
	/// • "?" direkt hinter der Bezeichnung
	/// • Tooltip über eigenes Overlay → nie überdeckt, nie außerhalb des Fensters
	/// • alle Texte lokalisiert (lang/*.json)
	/// </summary>
	internal static class SettingsGui
	{
		private const float LABEL_WIDTH = 300f;
		private const float SLIDER_WIDTH = 260f;
		private const float VALUE_WIDTH = 110f;

		private static GUIStyle? tipStyle;
		private static GUIStyle? boldStyle;
		private static GUIStyle? headerCell;
		private static GUIStyle? valueCell;
		private static GUIStyle? toggleStyle;

		// erfasster Settings-Bereich (Overlay-Koordinaten)
		private static float areaLeft;
		private static float areaTop;
		private static float areaWidth = 600f;

		private static readonly GUILayoutOption[] noExpand = { ExpandWidth(false) };

		// =================================================
		// EINSTIEG
		// =================================================
		internal static void Draw(UnityModManager.ModEntry modEntry)
		{
			Loc.UpdateLanguage();
			EnsureStyles();
			CaptureArea();

			if (Net.IsClient)
			{
				BeginVertical(GUI.skin.box);
				Label($"<b>{Loc.T("ui.hostControlled")}</b>", boldStyle);
				EndVertical();
				Space(2);
				DrawDebugArea(Main.Settings, clientOnly: true);
				DrawTooltip();
				return;
			}

			var s = Main.Settings;

			DrawTurntable(s);
			DrawBrakePipe(s);
			DrawCouplers(s);
			DrawBuffers(s);
			DrawDerail(s);
			DrawWheels(s);
			DrawEffects(s);
			DrawDebugArea(s, clientOnly: false);

			DrawTooltip();
		}

		/// <summary>Debug-Bereich nur bei aktivem Hauptschalter; Schalter ganz unten rechts.</summary>
		private static void DrawDebugArea(Settings s, bool clientOnly)
		{
			if (s.showDebug)
				DrawDebug(s, clientOnly);

			BeginHorizontal();
			FlexibleSpace();
			s.showDebug = GUILayout.Toggle(s.showDebug, Loc.T("set.debug.show"), toggleStyle, ToggleHeight());
			Tip(Loc.T("tip.debug.show"));
			EndHorizontal();
		}

		// =================================================
		// ABSCHNITTE
		// =================================================
		private static void DrawTurntable(Settings s)
		{
			Section("ui.title.turntable");

			s.enableTurntableTweaks = Toggle(s.enableTurntableTweaks, "set.turntable.enable", Loc.T("tip.turntable.enable"));

			if (s.enableTurntableTweaks)
			{
				Space(5);
				LabelWithTip("set.turntable.speed", Loc.T("tip.turntable.speed", s.turntableRotationSpeedMultiplier));
				BeginHorizontal();
				PresetButton(ref s.turntableRotationSpeedMultiplier, 0.25f, "x0.25");
				PresetButton(ref s.turntableRotationSpeedMultiplier, 0.50f, "x0.5");
				PresetButton(ref s.turntableRotationSpeedMultiplier, 0.75f, "x0.75");
				PresetButton(ref s.turntableRotationSpeedMultiplier, 1.00f, "x1.0");
				FlexibleSpace();
				EndHorizontal();

				Space(5);
				string snapText = s.snapAngleToleranceDeg <= 0.01f ? Loc.T("val.snap.none")
					: s.snapAngleToleranceDeg >= 179.99f ? Loc.T("val.snap.next")
					: $"{s.snapAngleToleranceDeg:0}°";

				s.snapAngleToleranceDeg = Slider("set.turntable.snap", snapText, s.snapAngleToleranceDeg, 0f, 180f, 10f,
					Loc.T("tip.turntable.snap", s.snapAngleToleranceDeg));

				if (s.snapAngleToleranceDeg > 0f)
					s.enablePushToDetect = Toggle(s.enablePushToDetect, "set.turntable.push", Loc.T("tip.turntable.push"));
				else
					s.enablePushToDetect = false;

				Space(5);
				LabelWithTip("set.turntable.sound", Loc.T("tip.turntable.sound"));
				BeginHorizontal();
				SoundButton(s, TurntableWarningSound.DashWarningBell, "val.sound.bell");
				SoundButton(s, TurntableWarningSound.TrainBell_DH4, "val.sound.horn");
				FlexibleSpace();
				EndHorizontal();

				Space(5);
				s.turntableBeacon = Toggle(s.turntableBeacon, "set.turntable.beacon", Loc.T("tip.turntable.beacon"));
			}

			EndSection();
		}

		private static void DrawBrakePipe(Settings s)
		{
			Section("ui.title.brakepipe");
			s.enableAsymmetricCockVenting = Toggle(s.enableAsymmetricCockVenting, "set.brake.venting", Loc.T("tip.brake.venting"));


			Space(5);
			s.enableAirBrakeSim = Toggle(s.enableAirBrakeSim, "set.air.enable", Loc.T("tip.air.enable"));

			Space(5);
			s.enableTractionCut = Toggle(s.enableTractionCut, "set.traction.enable", Loc.T("tip.traction.enable"));

			if (s.enableTractionCut)
			{
				s.tractionCutBelowBar = Slider("set.traction.below", $"{s.tractionCutBelowBar:0.0} bar", s.tractionCutBelowBar, 2f, 4.5f, 0.1f,
					Loc.T("tip.traction.below", s.tractionCutBelowBar.ToString("0.0"), (s.tractionCutBelowBar + 0.5f).ToString("0.0")));
			}

			if (s.enableAirBrakeSim)
			{
				Space(5);
				s.enableBrakeFaults = Toggle(s.enableBrakeFaults, "set.fault.enable", Loc.T("tip.fault.enable"));

				if (s.enableBrakeFaults)
				{
					s.faultChanceHigh = Slider("set.fault.high", $"{s.faultChanceHigh:0} %", s.faultChanceHigh, 0f, 10f, 1f,
						Loc.T("tip.fault.high", s.faultChanceHigh.ToString("0")));
					s.faultChanceLow = Slider("set.fault.low", $"{s.faultChanceLow:0} %", s.faultChanceLow, 0f, 20f, 1f,
						Loc.T("tip.fault.low", s.faultChanceLow.ToString("0"), (5f * s.faultChanceHigh + 5f * s.faultChanceLow).ToString("0")));
					s.faultWeightApply = Slider("set.fault.apply", $"{s.faultWeightApply:0} %", s.faultWeightApply, 0f, 100f, 5f, Loc.T("tip.fault.apply"));
					s.faultWeightRelease = Slider("set.fault.release", $"{s.faultWeightRelease:0} %", s.faultWeightRelease, 0f, 100f, 5f, Loc.T("tip.fault.release"));
					s.faultWeightDelay = Slider("set.fault.delay", $"{s.faultWeightDelay:0} %", s.faultWeightDelay, 0f, 100f, 5f, Loc.T("tip.fault.delay"));
					s.faultWeightPressure = Slider("set.fault.pressure", $"{s.faultWeightPressure:0} %", s.faultWeightPressure, 0f, 100f, 5f, Loc.T("tip.fault.pressure"));
					s.faultWeightSelfVent = Slider("set.fault.selfvent", $"{s.faultWeightSelfVent:0} %", s.faultWeightSelfVent, 0f, 100f, 5f, Loc.T("tip.fault.selfvent"));
				}
			}

			EndSection();
		}

		private static void DrawCouplers(Settings s)
		{
			Section("ui.title.couplers");

			s.enableCouplerFailure = Toggle(s.enableCouplerFailure, "set.coupler.enable", Loc.T("tip.coupler.enable"));

			if (s.enableCouplerFailure)
			{
				Space(5);
				s.enableStressCouplerBodyDamage = Toggle(s.enableStressCouplerBodyDamage, "set.coupler.damage",
					Loc.T("tip.coupler.damage", (CouplerStress.BODY_DAMAGE_ON_BREAK / 100f).ToString("0.#")));

				float kN = s.customBreakForce / 1000f;
				kN = Slider("set.coupler.force", $"{kN:0} kN", kN, 10f, 1500f, 10f,
					Loc.T("tip.coupler.force", kN.ToString("0"), (kN / 9.81f).ToString("0")));
				s.customBreakForce = kN * 1000f;

				Space(5);
				s.enableBrokenChains = Toggle(s.enableBrokenChains, "set.chains.enable", Loc.T("tip.chains.enable"));

				if (s.enableBrokenChains)
				{
					s.chainRepairThreshold = Slider("set.chains.threshold", $"{s.chainRepairThreshold:0.0} %",
						s.chainRepairThreshold, 0.1f, 10f, 0.1f,
						Loc.T("tip.chains.threshold", s.chainRepairThreshold.ToString("0.0")));
				}

				s.enableBufferTearOff = Toggle(s.enableBufferTearOff, "set.chains.buffers", Loc.T("tip.chains.buffers"));

				Space(5);
				if (Button(Loc.T("ui.restoreDefaults"), Width(LABEL_WIDTH)))
				{
					s.customBreakForce = 750000f;
					s.chainRepairThreshold = 0.5f;
				}
			}

			EndSection();
		}

		private static void DrawBuffers(Settings s)
		{
			Section("ui.title.buffers");

			s.enableBufferSprings = Toggle(s.enableBufferSprings, "set.buffer.enable", Loc.T("tip.buffer.enable"));

			EndSection();
		}

		private static void DrawDerail(Settings s)
		{
			Section("ui.title.derail");

			s.enableDynamicDerailRisk = Toggle(s.enableDynamicDerailRisk, "set.derail.enable", Loc.T("tip.derail.enable"));

			if (s.enableDynamicDerailRisk)
			{
				Space(5);
				s.baseSafeSpeed = Slider("set.derail.safeSpeed", $"{s.baseSafeSpeed:0} km/h", s.baseSafeSpeed, 0f, 25f, 1f,
					Loc.T("tip.derail.safeSpeed", s.baseSafeSpeed.ToString("0")));

				s.derailInterval = Slider("set.derail.interval", $"{s.derailInterval:0} s", s.derailInterval, 5f, 15f, 1f,
					Loc.T("tip.derail.interval", s.derailInterval.ToString("0")));

				if (s.showDebug && s.enableDerailDebug)
				{
					s.riskIncreasePerHit = Slider("set.derail.riskGain", $"+{s.riskIncreasePerHit:0.0}", s.riskIncreasePerHit, 0.5f, 2f, 0.1f,
						Loc.T("tip.derail.riskGain"));

					s.riskDecreaseOnFail = Slider("set.derail.riskDecay", $"-{s.riskDecreaseOnFail:0.00}", s.riskDecreaseOnFail, 0.1f, 1f, 0.05f,
						Loc.T("tip.derail.riskDecay"));

					int hits = Mathf.CeilToInt(s.riskThreshold / Mathf.Max(0.01f, s.riskIncreasePerHit));
					s.riskThreshold = Slider("set.derail.riskThreshold", $"{s.riskThreshold:0.0}", s.riskThreshold, 1f, 5f, 0.1f,
						Loc.T("tip.derail.riskThreshold", hits));
				}

				Space(5);
				LabelWithTip("set.derail.influence", Loc.T("tip.derail.influence"));
				BeginHorizontal();
				ScalingButton(s, DamageScalingMode.Half, "val.low");
				ScalingButton(s, DamageScalingMode.Normal, "val.medium");
				ScalingButton(s, DamageScalingMode.High, "val.high");
				FlexibleSpace();
				EndHorizontal();

				Space(5);
				LabelWithTip("set.derail.preview", Loc.T("tip.derail.preview", s.derailInterval.ToString("0")));
				DrawDerailTable(s);
			}

			Space(5);
			s.enableDerailFriction = Toggle(s.enableDerailFriction, "set.derail.friction", Loc.T("tip.derail.friction"));
			s.enableBogieTearOff = Toggle(s.enableBogieTearOff, "set.derail.bogieTear", Loc.T("tip.derail.bogieTear"));
			//if (s.enableBogieTearOff)
			//{
			//	s.bogieTearForceKN = Slider("set.derail.bogieForce", $"{s.bogieTearForceKN:0} kN", s.bogieTearForceKN, 500f, 15000f, 100f,
			//		Loc.T("tip.derail.bogieForce", s.bogieTearForceKN.ToString("0"), (s.bogieTearForceKN * 4f).ToString("0")));
			//}

			EndSection();
		}

		private static void DrawWheels(Settings s)
		{
			Section("ui.title.wheels");

			s.enableWheelDamage = Toggle(s.enableWheelDamage, "set.wheel.enable", Loc.T("tip.wheel.enable"));

			if (s.enableWheelDamage)
			{
				Space(5);
				s.enableBrakeOverheatDamage = Toggle(s.enableBrakeOverheatDamage, "set.wheel.overheat", Loc.T("tip.wheel.overheat"));

				if (s.enableBrakeOverheatDamage)
				{
					float example = WheelDamage.OverheatTierDamage(750f) * s.overheatBaseDamage * Cars.DamageSpeedMultiplier(60f) / 100f;
					s.overheatBaseDamage = Slider("set.wheel.overheatMult", $"{s.overheatBaseDamage * 100f:0} %", s.overheatBaseDamage, 0f, 1f, 0.01f,
						Loc.T("tip.wheel.overheatMult", (s.overheatBaseDamage * 100f).ToString("0"), example.ToString("0.00")));
				}

				Space(5);
				s.enableWheelslideDamage = Toggle(s.enableWheelslideDamage, "set.wheel.slide", Loc.T("tip.wheel.slide"));

				if (s.enableWheelslideDamage)
				{
					float example = 50f * s.wheelslideBaseDamage * Cars.DamageSpeedMultiplier(60f) / 100f;
					s.wheelslideBaseDamage = Slider("set.wheel.slideMult", $"{s.wheelslideBaseDamage * 100f:0} %", s.wheelslideBaseDamage, 0f, 1f, 0.01f,
						Loc.T("tip.wheel.slideMult", (s.wheelslideBaseDamage * 100f).ToString("0"), example.ToString("0.00")));
				}
			}

			EndSection();
		}

		private static void DrawEffects(Settings s)
		{
			Section("ui.title.effects");

			s.enableFlatspotSound = Toggle(s.enableFlatspotSound, "set.effects.sound", Loc.T("tip.effects.sound"));

			Space(5);
			s.enableDamageWobble = Toggle(s.enableDamageWobble, "set.effects.wobble", Loc.T("tip.effects.wobble"));

			EndSection();
		}

		private static void DrawDebug(Settings s, bool clientOnly)
		{
			Section("ui.title.debug");

			if (!clientOnly)
				s.enableDerailDebug = Toggle(s.enableDerailDebug, "set.debug.derailDebug", Loc.T("tip.debug.derailDebug"));


			LabelWithTip("set.debug.logs", Loc.T("tip.debug.logs"));
			BeginHorizontal();
			s.enableTurntableLog = GUILayout.Toggle(s.enableTurntableLog, Loc.T("log.turntable"), toggleStyle, ToggleHeight());
			Space(12);
			s.enableBrakepipeLog = GUILayout.Toggle(s.enableBrakepipeLog, Loc.T("log.brakepipe"), toggleStyle, ToggleHeight());
			Space(12);
			s.enableCouplerLog = GUILayout.Toggle(s.enableCouplerLog, Loc.T("log.coupler"), toggleStyle, ToggleHeight());
			FlexibleSpace();
			EndHorizontal();
			BeginHorizontal();
			s.enableDerailLog = GUILayout.Toggle(s.enableDerailLog, Loc.T("log.derail"), toggleStyle, ToggleHeight());
			Space(12);
			s.enableRiskLog = GUILayout.Toggle(s.enableRiskLog, Loc.T("log.risk"), toggleStyle, ToggleHeight());
			Space(12);
			s.enableWheelLog = GUILayout.Toggle(s.enableWheelLog, Loc.T("log.wheel"), toggleStyle, ToggleHeight());
			FlexibleSpace();
			EndHorizontal();

			EndSection();
		}

		// =================================================
		// VORSCHAU-TABELLE
		// =================================================
		private static void DrawDerailTable(Settings s)
		{
			float[] speeds = { 30f, 60f, 90f };
			float[] damages = { 0f, 25f, 50f, 75f, 100f };

			BeginHorizontal();
			Label(Loc.T("ui.damage"), headerCell, Width(110));
			foreach (float sp in speeds)
				Label($"{sp:0} km/h", headerCell, Width(110));
			FlexibleSpace();
			EndHorizontal();

			foreach (float d in damages)
			{
				BeginHorizontal();
				Label($"{d:0} %", headerCell, Width(110));

				foreach (float sp in speeds)
				{
					float chance = DerailMath.Chance(d, sp, d >= 100f, s);
					valueCell!.normal.textColor = ChanceColor(chance);
					Label($"{chance * 100f:0.0} %", valueCell, Width(110));
				}

				FlexibleSpace();
				EndHorizontal();
			}
		}

		/// <summary>Wie in der alten Version: grün bis 0,9 %, gelb bis 5 %, orange bis 25 %, sonst rot.</summary>
		private static Color ChanceColor(float chance01)
		{
			if (chance01 <= 0.009f) return Color.green;
			if (chance01 <= 0.05f) return Color.yellow;
			if (chance01 <= 0.25f) return new Color(1f, 0.5f, 0f);
			return Color.red;
		}

		// =================================================
		// BAUSTEINE
		// =================================================
		private static void EnsureStyles()
		{
			if (tipStyle != null)
				return;

			tipStyle = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, richText = true };
			tipStyle.normal.textColor = new Color(1f, 0.8f, 0.3f);

			boldStyle = new GUIStyle(GUI.skin.label) { richText = true, wordWrap = true };

			headerCell = new GUIStyle(GUI.skin.box) { alignment = TextAnchor.MiddleCenter };
			headerCell.normal.textColor = Color.white;

			valueCell = new GUIStyle(GUI.skin.box) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };

			// Unterlängen (g, j, p, q, y) wurden im Standard-Toggle unten abgeschnitten:
			// nicht mehr beschneiden, feste Höhe aufheben, Text mittig ausrichten
			toggleStyle = new GUIStyle(GUI.skin.toggle)
			{
				clipping = TextClipping.Overflow,
				fixedHeight = 0f,
				alignment = TextAnchor.MiddleLeft,
				wordWrap = false
			};
		}

		private static GUILayoutOption[]? toggleHeight;

		/// <summary>Zeilenhöhe der Toggles: Schrifthöhe plus Luft für Unterlängen, keine Breitenausdehnung.</summary>
		private static GUILayoutOption[] ToggleHeight()
		{
			if (toggleHeight == null)
			{
				float h = Mathf.Max(22f, toggleStyle!.lineHeight + 8f);
				toggleHeight = new[] { ExpandWidth(false), MinHeight(h) };
			}

			return toggleHeight;
		}

		private static void Section(string titleKey)
		{
			BeginVertical(GUI.skin.box);
			Space(3);
			Label($"<b>{Loc.T(titleKey)}</b>", boldStyle);
			Space(3);
		}

		private static void EndSection()
		{
			Space(5);
			EndVertical();
			Space(2);
		}

		private static void Tip(string tip)
		{
			Label(new GUIContent(" ?", tip), tipStyle, noExpand);
		}

		private static void LabelWithTip(string labelKey, string tip)
		{
			BeginHorizontal();
			Label(Loc.T(labelKey), noExpand);
			Tip(tip);
			FlexibleSpace();
			EndHorizontal();
		}

		private static bool Toggle(bool value, string labelKey, string tip)
		{
			BeginHorizontal();
			value = GUILayout.Toggle(value, Loc.T(labelKey), toggleStyle, ToggleHeight());
			Tip(tip);
			FlexibleSpace();
			EndHorizontal();
			return value;
		}

		/// <summary>Bezeichnung + "?" in fester Breite, danach Slider und Wert.</summary>
		private static float Slider(string labelKey, string valueText, float value, float min, float max, float step, string tip)
		{
			BeginHorizontal();

			BeginHorizontal(Width(LABEL_WIDTH));
			Label(Loc.T(labelKey), noExpand);
			Tip(tip);
			FlexibleSpace();
			EndHorizontal();

			BeginVertical(Width(SLIDER_WIDTH));
			Space(8);
			float raw = HorizontalSlider(value, min, max, Width(SLIDER_WIDTH));
			EndVertical();

			Label(valueText, Width(VALUE_WIDTH));
			FlexibleSpace();
			EndHorizontal();

			if (step > 0f)
				raw = Mathf.Round(raw / step) * step;

			return Mathf.Clamp(raw, min, max);
		}

		private static void PresetButton(ref float field, float value, string label)
		{
			bool active = Mathf.Abs(field - value) < 0.001f;
			var prev = GUI.color;
			if (active) GUI.color = Color.green;

			if (Button(label, Width(100)))
				field = value;

			GUI.color = prev;
		}

		private static void SoundButton(Settings s, TurntableWarningSound value, string labelKey)
		{
			bool active = s.turntableWarningSound == value;
			var prev = GUI.color;
			if (active) GUI.color = Color.green;

			if (Button(Loc.T(labelKey), Width(205)) && !active)
			{
				s.turntableWarningSound = value;
				TurntableTweaks.NotifyBellSoundChanged();
			}

			GUI.color = prev;
		}

		private static void ScalingButton(Settings s, DamageScalingMode value, string labelKey)
		{
			bool active = s.damageScaling == value;
			var prev = GUI.color;
			if (active) GUI.color = Color.green;

			if (Button(Loc.T(labelKey), Width(135)))
				s.damageScaling = value;

			GUI.color = prev;
		}

		// =================================================
		// TOOLTIP (Overlay über dem UMM-Fenster)
		// =================================================
		private static Vector2 ToOverlay(Vector2 local)
		{
			Vector2 screen = GUIUtility.GUIToScreenPoint(local);
			return GUI.matrix.inverse.MultiplyPoint3x4(screen);
		}

		/// <summary>Erster Aufruf in Draw: Lage und Breite des Settings-Bereichs merken.</summary>
		private static void CaptureArea()
		{
			Rect r = GUILayoutUtility.GetRect(0f, 0f, ExpandWidth(true));

			if (Event.current.type != EventType.Repaint)
				return;

			Vector2 left = ToOverlay(new Vector2(r.xMin, r.yMin));
			Vector2 right = ToOverlay(new Vector2(r.xMax, r.yMin));

			areaLeft = left.x;
			areaTop = left.y;
			areaWidth = Mathf.Max(200f, right.x - left.x);
		}

		/// <summary>Letzter Aufruf in Draw.</summary>
		private static void DrawTooltip()
		{
			if (Event.current.type != EventType.Repaint)
				return;

			string tip = GUI.tooltip;
			GUI.tooltip = ""; // sonst zeigt UMM seinen eigenen Tooltip zusätzlich

			if (string.IsNullOrEmpty(tip))
				return;

			Vector2 mouse = ToOverlay(Event.current.mousePosition);
			Rect window = UmmWindowRect();

			float width = Mathf.Clamp(areaWidth * 0.45f, 320f, 560f);
			width = Mathf.Min(width, areaWidth);

			var style = TooltipOverlay.LabelStyle(GUI.skin);
			float height = style.CalcHeight(new GUIContent(tip), width);

			float minX = Mathf.Max(areaLeft, window.xMin);
			float maxX = Mathf.Min(areaLeft + areaWidth, window.xMax);
			float minY = window.yMin;
			float maxY = window.yMax;

			// waagerecht: links der Maus, sonst rechts, sonst eingeklemmt
			float x = mouse.x - width - 16f;
			if (x < minX)
			{
				x = mouse.x + 20f;
				if (x + width > maxX)
					x = Mathf.Clamp(maxX - width, minX, maxX);
			}

			// senkrecht: unter der Maus, sonst darüber, sonst eingeklemmt
			float y = mouse.y + 18f;
			if (y + height > maxY)
			{
				y = mouse.y - height - 8f;
				if (y < minY)
					y = Mathf.Clamp(maxY - height, minY, maxY);
			}

			TooltipOverlay.Show(tip, new Rect(x, y, width, height), GUI.matrix, GUI.skin);
		}

		private static FieldInfo? windowRectField;
		private static PropertyInfo? uiInstanceProperty;
		private static FieldInfo? uiInstanceField;
		private static bool windowResolved;

		private static Rect UmmWindowRect()
		{
			try
			{
				if (!windowResolved)
				{
					windowResolved = true;
					var uiType = typeof(UnityModManager).GetNestedType("UI", BindingFlags.Public | BindingFlags.NonPublic);

					if (uiType != null)
					{
						uiInstanceProperty = uiType.GetProperty("Instance", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
						uiInstanceField = uiType.GetField("Instance", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
						windowRectField = uiType.GetField("mWindowRect", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
					}
				}

				object? ui = uiInstanceProperty?.GetValue(null) ?? uiInstanceField?.GetValue(null);

				if (ui != null && windowRectField != null && windowRectField.GetValue(ui) is Rect rect && rect.width > 0f)
					return rect;
			}
			catch
			{
				// Fallback unten
			}

			Vector2 size = GUI.matrix.inverse.MultiplyPoint3x4(new Vector3(Screen.width, Screen.height, 0f));
			return new Rect(0f, 0f, size.x, size.y);
		}
	}
}
