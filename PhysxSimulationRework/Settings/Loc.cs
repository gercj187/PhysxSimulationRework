using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace PhysxSimulationRework
{
	/// <summary>
	/// Übersetzungen aus dem Ordner lang\ der Mod (eine Datei &lt;code&gt;.json pro Spielsprache, flache Schlüssel → Text).
	/// Die Dateien liegen offen im Mod-Verzeichnis, damit Muttersprachler Fehler selbst korrigieren können.
	/// Englisch steckt zusätzlich in der DLL: Rückfall, falls der Ordner, eine Datei oder ein Schlüssel fehlt.
	/// Sprache folgt der Spielsprache (I2 Localization, per Reflection gelesen).
	/// Reihenfolge: Spielsprache → Englisch (Datei) → Englisch (eingebaut) → Schlüssel.
	/// </summary>
	internal static class Loc
	{
		private const string Fallback = "en";
		private const string LangFolder = "lang";

		private static readonly Dictionary<string, Dictionary<string, string>> tables =
			new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

		private static Dictionary<string, string>? current;
		private static Dictionary<string, string>? fallback;
		private static string currentCode = "";
		private static float nextLanguageCheck;

		private static PropertyInfo? languageCodeProperty;
		private static bool languagePropertyResolved;

		internal static void Init()
		{
			tables.Clear();

			// 1. Dateien im Mod-Ordner
			int files = 0;
			string dir = Main.Mod != null ? Path.Combine(Main.Mod.Path, LangFolder) : "";
			if (dir.Length > 0 && Directory.Exists(dir))
			{
				foreach (var file in Directory.GetFiles(dir, "*.json"))
				{
					try
					{
						tables[Path.GetFileNameWithoutExtension(file)] = Parse(File.ReadAllText(file));
						files++;
					}
					catch (Exception ex)
					{
						ModLog.Error($"Language file {Path.GetFileName(file)} invalid: {ex.Message}");
					}
				}
			}
			else
			{
				ModLog.Warn($"Language folder '{LangFolder}' not found in the mod folder - using built-in English");
			}

			// 2. Eingebautes Englisch füllt fehlende englische Schlüssel auf
			var builtIn = LoadEmbeddedEnglish();
			if (!tables.TryGetValue(Fallback, out var en))
			{
				en = new Dictionary<string, string>();
				tables[Fallback] = en;
			}
			foreach (var pair in builtIn)
			{
				if (!en.TryGetValue(pair.Key, out var text) || string.IsNullOrEmpty(text))
					en[pair.Key] = pair.Value;
			}

			fallback = en;
			if (files > 0)
				ModLog.Info($"Languages loaded: {files} files");
			UpdateLanguage(true);
		}

		private static Dictionary<string, string> LoadEmbeddedEnglish()
		{
			try
			{
				var asm = Assembly.GetExecutingAssembly();
				using (var stream = asm.GetManifestResourceStream("lang." + Fallback + ".json"))
				{
					if (stream == null)
						return new Dictionary<string, string>();
					using (var reader = new StreamReader(stream))
						return Parse(reader.ReadToEnd());
				}
			}
			catch (Exception ex)
			{
				ModLog.Error($"Built-in English invalid: {ex.Message}");
				return new Dictionary<string, string>();
			}
		}

		private static Dictionary<string, string> Parse(string json)
		{
			var obj = JObject.Parse(json);
			var table = new Dictionary<string, string>();
			foreach (var prop in obj.Properties())
				table[prop.Name] = (string?)prop.Value ?? "";
			return table;
		}

		/// <summary>Spielsprache höchstens alle 2 s neu abfragen.</summary>
		internal static void UpdateLanguage(bool force = false)
		{
			if (!force && Time.unscaledTime < nextLanguageCheck)
				return;

			nextLanguageCheck = Time.unscaledTime + 2f;

			string code = MapCode(ReadGameLanguageCode());
			if (code == currentCode && current != null)
				return;

			currentCode = code;

			if (!tables.TryGetValue(code, out current))
				current = fallback;
		}

		private static string ReadGameLanguageCode()
		{
			try
			{
				if (!languagePropertyResolved)
				{
					languagePropertyResolved = true;
					var type = Type.GetType("I2.Loc.LocalizationManager, I2.Localization");
					languageCodeProperty = type?.GetProperty("CurrentLanguageCode", BindingFlags.Public | BindingFlags.Static);
				}

				return languageCodeProperty?.GetValue(null) as string ?? Fallback;
			}
			catch
			{
				return Fallback;
			}
		}

		/// <summary>I2-Sprachcode → Dateiname.</summary>
		private static string MapCode(string raw)
		{
			string c = (raw ?? "").Trim().ToLowerInvariant().Replace('_', '-');

			if (c.StartsWith("zh"))
				return c.Contains("tw") || c.Contains("hant") || c.Contains("hk") ? "zh-TW" : "zh-CN";

			if (c.StartsWith("pt"))
				return c.Contains("br") ? "pt-BR" : "pt-PT";

			if (c.StartsWith("nb") || c.StartsWith("nn") || c.StartsWith("no"))
				return "no";

			return c.Length >= 2 ? c.Substring(0, 2) : Fallback;
		}

		internal static string T(string key)
		{
			if (current != null && current.TryGetValue(key, out var text) && !string.IsNullOrEmpty(text))
				return text;

			if (fallback != null && fallback.TryGetValue(key, out text) && !string.IsNullOrEmpty(text))
				return text;

			return key;
		}

		internal static string T(string key, params object[] args)
		{
			string format = T(key);

			try { return string.Format(format, args); }
			catch (FormatException) { return format; }
		}
	}
}
