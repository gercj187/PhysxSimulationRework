using UnityEngine;

namespace PhysxSimulationRework
{
	/// <summary>
	/// Zeichnet den Tooltip in einem eigenen GUI.Window, das jeden Frame nach vorne geholt wird.
	/// Dadurch liegt er ÜBER dem Fenster des Mod Managers (ein in Draw gezeichneter Tooltip
	/// würde von allem überdeckt, was UMM danach zeichnet).
	/// </summary>
	internal sealed class TooltipOverlay : MonoBehaviour
	{
		private const int WINDOW_ID = 0x50535254; // "PSRT"

		private static TooltipOverlay? instance;

		private static string text = "";
		private static Rect rect;
		private static Matrix4x4 matrix = Matrix4x4.identity;
		private static GUISkin? skin;
		private static int lastShownFrame = -10;

		private static GUIStyle? labelStyle;
		private static Texture2D? background;

		internal static GUIStyle LabelStyle(GUISkin s)
		{
			if (labelStyle == null)
			{
				labelStyle = new GUIStyle(s.label)
				{
					wordWrap = true,
					richText = true,
					padding = new RectOffset(10, 10, 8, 8),
					alignment = TextAnchor.UpperLeft
				};

				labelStyle.normal.textColor = Color.white;
			}

			return labelStyle;
		}

		internal static void Show(string tooltip, Rect guiRect, Matrix4x4 guiMatrix, GUISkin guiSkin)
		{
			EnsureExists();

			text = tooltip;
			rect = guiRect;
			matrix = guiMatrix;
			skin = guiSkin;
			lastShownFrame = Time.frameCount;

			if (instance != null && !instance.enabled)
				instance.enabled = true;
		}

		private static void EnsureExists()
		{
			if (instance != null)
				return;

			var go = new GameObject("PhysxSimulationRework_TooltipOverlay");
			DontDestroyOnLoad(go);
			instance = go.AddComponent<TooltipOverlay>();
		}

		private void OnGUI()
		{
			// nur solange Draw den Tooltip im aktuellen oder letzten Frame gemeldet hat;
			// sonst abschalten – ein aktives OnGUI kostet jedes Frame einen eigenen GUI-Durchlauf
			if (string.IsNullOrEmpty(text) || Time.frameCount - lastShownFrame > 1)
			{
				enabled = false;
				return;
			}

			var prevMatrix = GUI.matrix;
			var prevSkin = GUI.skin;

			GUI.matrix = matrix;
			if (skin != null)
				GUI.skin = skin;

			GUI.depth = -10000;
			GUI.Window(WINDOW_ID, rect, DrawWindow, GUIContent.none, GUIStyle.none);
			GUI.BringWindowToFront(WINDOW_ID);

			GUI.matrix = prevMatrix;
			GUI.skin = prevSkin;
		}

		private static void DrawWindow(int id)
		{
			var full = new Rect(0f, 0f, rect.width, rect.height);

			if (background == null)
			{
				background = new Texture2D(1, 1);
				background.SetPixel(0, 0, new Color(0.06f, 0.06f, 0.06f, 1f));
				background.Apply();
			}

			// deckender Hintergrund
			GUI.DrawTexture(full, background);

			// 2 px gelbe Linie oben
			var prev = GUI.color;
			GUI.color = new Color(1f, 0.8f, 0.3f, 1f);
			GUI.DrawTexture(new Rect(0f, 0f, rect.width, 2f), Texture2D.whiteTexture);
			GUI.color = prev;

			GUI.Label(full, text, LabelStyle(GUI.skin));
		}
	}
}
