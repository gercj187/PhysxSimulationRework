using System.Collections.Generic;
using UnityEngine;

namespace PhysxSimulationRework
{
	/// <summary>
	/// Debug-Overlay der Druckluftbremse für den Zug, in dem der Spieler sitzt/steht.
	///
	/// Eine Spalte je Fahrzeug in Zugreihenfolge: Name/ID, Hauptluftleitung, Vorratsluftbehälter,
	/// Bremszylinder (Überdruck in bar). Farbe nach Anteil vom Sollwert:
	/// &lt; 25 % rot, &lt; 50 % orange, &lt; 75 % gelb, &lt; 100 % grün, voll = blau.
	/// Bremszylinder umgekehrt: gelöst (0 bar) = blau, Vollbremsung = rot.
	/// Sollwerte: Leitung und Vorrat 5 bar, Zylinder 3,8 bar (Vollbremsung).
	///
	/// Eigene Komponente, nur aktiv, wenn eingeschaltet (OnGUI kostet sonst jedes Frame).
	/// </summary>
	internal sealed class BrakeOverlay : MonoBehaviour
	{
		private const float PIPE_FULL = 5.0f;
		private const float RESERVOIR_FULL = 5.0f;
		private const float MAIN_RESERVOIR_FULL = 8.0f;   // Hauptluftbehälter der Lok
		private const float CYLINDER_FULL = 3.8f;
		private const float COL_WIDTH = 96f;
		private const int MAX_CARS = 60;

		private static readonly Color Red = new Color(0.95f, 0.25f, 0.2f);
		private static readonly Color Orange = new Color(1f, 0.6f, 0.15f);
		private static readonly Color Yellow = new Color(1f, 0.92f, 0.2f);
		private static readonly Color Green = new Color(0.3f, 0.9f, 0.35f);
		private static readonly Color Blue = new Color(0.35f, 0.65f, 1f);

		private readonly List<TrainCar> cars = new List<TrainCar>();
		private GUIStyle? cell, head, label;
		private GUIStyle? alert;
		private Texture2D? white;
		private Vector2 scroll;
		private float nextCollect;

		private void Collect()
		{
			cars.Clear();
			var car = PlayerManager.Car;
			if (car == null || car.trainset == null)
				return;

			var list = car.trainset.cars;
			for (int i = 0; i < list.Count && cars.Count < MAX_CARS; i++)
			{
				if (list[i] != null)
					cars.Add(list[i]);
			}
		}

		private void EnsureStyles()
		{
			if (cell != null)
				return;

			white = new Texture2D(1, 1);
			white.SetPixel(0, 0, Color.white);
			white.Apply();

			cell = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, fontSize = 13 };
			cell.normal.textColor = Color.black;
			head = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 12, wordWrap = false, clipping = TextClipping.Clip };
			head.normal.textColor = Color.white;
			label = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleLeft, fontSize = 12 };
			label.normal.textColor = Color.white;
			alert = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, fontSize = 16 };
			alert.normal.textColor = new Color(1f, 0.15f, 0.15f);
		}

		private static Color ColorFor(float value, float full, bool inverted)
		{
			float x = full > 0f ? value / full : 0f;
			if (inverted)
				x = 1f - x;   // Zylinder: gelöst (0 bar) = gut = blau, Vollbremsung = rot
			if (x >= 0.995f) return Blue;
			if (x >= 0.75f) return Green;
			if (x >= 0.5f) return Yellow;
			if (x >= 0.25f) return Orange;
			return Red;
		}

		private void Cell(Rect r, float value, float full, bool inverted = false)
		{
			var old = GUI.color;
			GUI.color = ColorFor(value, full, inverted);
			GUI.DrawTexture(r, white);
			GUI.color = old;
			GUI.Label(r, value.ToString("0.00"), cell);
		}

		private void OnGUI()
		{
			if (Time.unscaledTime >= nextCollect)
			{
				nextCollect = Time.unscaledTime + 0.5f;
				Collect();
			}

			if (cars.Count == 0)
				return;

			EnsureStyles();

			const float labelW = 92f, rowH = 22f, pad = 6f;
			// Bremsstörungen an: eine Zeile mehr für das rote "!!!"
			bool faults = Main.Active.enableBrakeFaults && Main.Active.enableAirBrakeSim;
			float rows = faults ? 5f : 4f;
			float contentW = cars.Count * COL_WIDTH;
			float boxW = Mathf.Min(Screen.width - 20f, labelW + contentW + pad * 2f);
			float boxH = pad * 2f + rowH * rows + 16f;
			var box = new Rect(10f, 10f, boxW, boxH);

			var oldColor = GUI.color;
			GUI.color = new Color(0f, 0f, 0f, 0.75f);
			GUI.DrawTexture(box, white);
			GUI.color = oldColor;

			float y0 = box.y + pad;
			GUI.Label(new Rect(box.x + pad, y0 + rowH * 0f, labelW, rowH), Loc.T("ov.id"), label);
			GUI.Label(new Rect(box.x + pad, y0 + rowH * 1f, labelW, rowH), Loc.T("ov.pipe"), label);
			GUI.Label(new Rect(box.x + pad, y0 + rowH * 2f, labelW, rowH), Loc.T("ov.reservoir"), label);
			GUI.Label(new Rect(box.x + pad, y0 + rowH * 3f, labelW, rowH), Loc.T("ov.cylinder"), label);

			var view = new Rect(box.x + pad + labelW, y0, box.width - labelW - pad * 2f, rowH * rows + 14f);
			scroll = GUI.BeginScrollView(view, scroll, new Rect(0f, 0f, contentW, rowH * rows), contentW > view.width, false);

			for (int i = 0; i < cars.Count; i++)
			{
				var car = cars[i];
				if (car == null)
					continue;

				float x = i * COL_WIDTH;
				GUI.Label(new Rect(x, 0f, COL_WIDTH - 4f, rowH), car.ID, head);

				var bs = car.brakeSystem;
				if (bs == null)
					continue;

				float pipe = Mathf.Max(0f, bs.brakePipePressure - 1f);
				// Lok: Hauptluftbehälter (8 bar) statt Hilfsluftbehälter
				bool main = bs.hasCompressor;
				float res = Mathf.Max(0f, (main ? MainReservoir(bs) : bs.auxReservoirPressure) - 1f);
				float cyl = Mathf.Max(0f, bs.brakeCylinderPressureUnsmoothed - 1f);

				Cell(new Rect(x + 2f, rowH * 1f + 1f, COL_WIDTH - 8f, rowH - 2f), pipe, PIPE_FULL);
				Cell(new Rect(x + 2f, rowH * 2f + 1f, COL_WIDTH - 8f, rowH - 2f), res, main ? MAIN_RESERVOIR_FULL : RESERVOIR_FULL);
				Cell(new Rect(x + 2f, rowH * 3f + 1f, COL_WIDTH - 8f, rowH - 2f), cyl, CYLINDER_FULL, true);

				if (faults && BrakeFaults.IsActive(car))
					GUI.Label(new Rect(x + 2f, rowH * 4f, COL_WIDTH - 8f, rowH), "!!!", alert);
			}

			GUI.EndScrollView();
		}

		private static HarmonyLib.AccessTools.FieldRef<DV.Simulation.Brake.BrakeSystem, float>? mainRef;
		private static bool mainSearched;

		/// <summary>Druck im Hauptluftbehälter (bar abs).</summary>
		private static float MainReservoir(DV.Simulation.Brake.BrakeSystem bs)
		{
			if (!mainSearched)
			{
				mainSearched = true;
				foreach (var name in new[] { "mainReservoirPressureUnsmoothed", "mainReservoirPressure" })
				{
					try { mainRef = HarmonyLib.AccessTools.FieldRefAccess<DV.Simulation.Brake.BrakeSystem, float>(name); break; }
					catch { mainRef = null; }
				}
			}

			return mainRef != null ? mainRef(bs) : bs.auxReservoirPressure;
		}

		private void OnDestroy()
		{
			if (white != null)
				Destroy(white);
		}
	}
}
