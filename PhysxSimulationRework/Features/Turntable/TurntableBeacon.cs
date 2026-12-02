using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace PhysxSimulationRework
{
	/// <summary>
	/// Gelbe Rundumleuchte mittig unter dem Träger der Drehscheibenbrücke (ca. 5,7 m über den Schienen).
	///
	/// Leuchtet, solange die Drehscheibe SELBST fährt: mit dem Hebel gefahren oder selbsttätig zum
	/// nächsten Gleis (Snap) – auch wenn sie vorher angeschoben wurde. Solange geschoben wird, bleibt sie aus.
	///
	/// Erkennung je Spieler aus der tatsächlichen Drehung der Brücke (läuft damit auch bei
	/// Multiplayer-Clients, deren Drehscheibe vom Host gestellt wird). Kein eigenes Modell nötig:
	/// Gehäuse aus Unity-Grundkörpern, zwei gegenüberliegende Spotlichter auf einem drehenden Reflektor,
	/// die Haube blitzt auf, wenn ein Lichtkegel zum Spieler zeigt.
	/// </summary>
	internal static class TurntableBeacon
	{
		internal const float HEIGHT = 5.73f;
		private const string NAME = "PSR Turntable Beacon";

		private static readonly HashSet<TurntableController> controllers = new HashSet<TurntableController>();
		private static readonly Dictionary<TurntableController, TurntableBeaconLight> beacons = new Dictionary<TurntableController, TurntableBeaconLight>();
		private static float nextScan;

		internal static bool Wanted => Main.Enabled && Main.Active.enableTurntableTweaks && Main.Active.turntableBeacon;

		internal static void Register(TurntableController tc)
		{
			if (tc != null)
				controllers.Add(tc);
		}

		/// <summary>Runner, alle 0,25 s: Leuchten anlegen oder entfernen.</summary>
		internal static void Tick()
		{
			if (!Wanted)
			{
				if (beacons.Count > 0)
					RemoveAll();
				return;
			}

			// Mod erst nach dem Laden der Welt eingeschaltet: Start() ist schon gelaufen → einmal suchen
			if (controllers.Count == 0 && Time.unscaledTime >= nextScan)
			{
				nextScan = Time.unscaledTime + 10f;
				foreach (var tc in Object.FindObjectsOfType<TurntableController>())
					controllers.Add(tc);
			}

			controllers.RemoveWhere(tc => tc == null);

			foreach (var tc in controllers)
			{
				if (beacons.TryGetValue(tc, out var b) && b != null)
					continue;
				if (tc.turntable == null || Excluded(tc))
					continue;

				beacons[tc] = Create(tc);
			}
		}

		// -------------------------------------------------
		// Ausnahme: große Museums-Drehscheibe in City South (CSW) bekommt keine Leuchte
		// -------------------------------------------------
		private const string MUSEUM_YARD = "CS";
		private const float MUSEUM_RANGE = 1500f;
		private static readonly Dictionary<TurntableController, bool> excluded = new Dictionary<TurntableController, bool>();

		private static bool Excluded(TurntableController tc)
		{
			if (excluded.TryGetValue(tc, out bool ex))
				return ex;

			ex = false;
			var station = FindStation(MUSEUM_YARD);
			if (station != null && Near(tc, station))
			{
				// die größte Drehscheibe um City South = die des Museums
				float mine = Size(tc);
				ex = true;
				foreach (var other in controllers)
				{
					if (other == null || other == tc || other.turntable == null || !Near(other, station))
						continue;
					if (Size(other) > mine)
					{
						ex = false;
						break;
					}
				}
				ModLog.Info($"Turntable beacon: '{tc.name}' near {MUSEUM_YARD}, bridge {mine:0.0} m → {(ex ? "museum turntable, no beacon" : "beacon")}");
			}

			excluded[tc] = ex;
			return ex;
		}

		private static bool Near(TurntableController tc, StationController station) =>
			(tc.turntable.transform.position - station.transform.position).sqrMagnitude < MUSEUM_RANGE * MUSEUM_RANGE;

		private static StationController? FindStation(string yard)
		{
			var all = StationController.allStations;
			if (all == null)
				return null;
			foreach (var st in all)
				if (st != null && st.stationInfo != null && st.stationInfo.YardID == yard)
					return st;
			return null;
		}

		/// <summary>Länge der Brücke (größte waagerechte Ausdehnung der sichtbaren Teile).</summary>
		private static float Size(TurntableController tc)
		{
			var tt = tc.turntable;
			var root = tt.visuals != null ? tt.visuals : tt.transform;
			var rs = root.GetComponentsInChildren<Renderer>(true);
			if (rs.Length == 0)
				return 0f;
			var b = rs[0].bounds;
			for (int i = 1; i < rs.Length; i++)
				b.Encapsulate(rs[i].bounds);
			return Mathf.Max(b.size.x, b.size.z);
		}

		private static TurntableBeaconLight Create(TurntableController tc)
		{
			var tt = tc.turntable;

			// Nicht an die Drehscheibe hängen: deren Objekte sind gedreht/skaliert (die Leuchte lag schräg).
			// Die Leuchte steht frei, senkrecht, und folgt der Drehscheibe jedes Frame (auch beim Verschieben der Welt).
			var root = new GameObject(NAME);
			root.transform.position = tt.transform.position + Vector3.up * HEIGHT;
			root.transform.rotation = Quaternion.identity;

			var light = root.AddComponent<TurntableBeaconLight>();
			light.Build(tc);

			if (ModLog.TurntableOn)
				ModLog.Turntable($"Beacon added on turntable '{tc.name}'");
			return light;
		}

		internal static void RemoveAll()
		{
			foreach (var b in beacons.Values)
				if (b != null)
					Object.Destroy(b.gameObject);
			beacons.Clear();
		}

		/// <summary>Welt entladen.</summary>
		internal static void Clear()
		{
			beacons.Clear();
			controllers.Clear();
			excluded.Clear();
			nextScan = 0f;
		}
	}

	[HarmonyPatch(typeof(TurntableController), "Start")]
	internal static class TurntableController_Start_Beacon
	{
		private static void Postfix(TurntableController __instance) => TurntableBeacon.Register(__instance);
	}

	/// <summary>
	/// Die Leuchte selbst: kopfüber unter der Brücke montiert, erkennt das Fahren und dreht den Leuchteinsatz.
	///
	/// Modell: wenn möglich die ORIGINAL-Rundumleuchte des Spiels (Gadget "Beacon" aus der Fahrzeug-Anpassung,
	/// mit Glas-Textur und drehendem Einsatz) – kopiert, ohne Spiel-Skripte. Gibt es die nicht, eigener Nachbau:
	/// Sockel wie das Original, Glas aus dem Mesh "BeaconLightGlass" (in der DLL), innen eine blinkende Kugel.
	/// </summary>
	internal sealed class TurntableBeaconLight : MonoBehaviour
	{
		private const float TURNS_PER_SECOND = 0.75f;     // 45 U/min
		private const float AFTERGLOW = 0.4f;             // s – kein Flackern zwischen zwei Physik-Schritten
		private const float SCALE = 1.5f;                 // Original ist ~16 cm breit – auf der Drehscheibe etwas größer
		private static readonly Color Amber = new Color(1f, 0.62f, 0.05f);

		private static readonly AccessTools.FieldRef<TurntableController, float> pushPos =
			AccessTools.FieldRefAccess<TurntableController, float>("pushingPositiveDirectionValue");
		private static readonly AccessTools.FieldRef<TurntableController, float> pushNeg =
			AccessTools.FieldRefAccess<TurntableController, float>("pushingNegativeDirectionValue");

		private static System.Type? gadgetType;
		private static bool gadgetTypeResolved;
		private static Mesh? glassMesh;
		private static bool loggedSource;

		private TurntableController? tc;
		private Transform? rotor;              // dreht sich (Einsatz des Originals bzw. eigener Rotor)
		private Quaternion rotorBase = Quaternion.identity;
		private Light[] beams = new Light[0];
		private Light? glow;
		private readonly List<Material> emissive = new List<Material>();   // leuchten beim Blitzen
		private readonly List<Material> owned = new List<Material>();      // von uns erzeugt → beim Zerstören freigeben
		private Material? blinkBall;
		private float lastY = float.NaN;
		private float litUntil;
		private bool lit;
		private float angle;

		private Renderer? baseR;    // Sockel (oben)
		private Renderer? glassR;   // Glas (unten)

		internal void Build(TurntableController controller)
		{
			tc = controller;

			var holder = new GameObject("Model").transform;
			holder.SetParent(transform, false);
			holder.localScale = Vector3.one * SCALE;

			bool original = BuildFromGame(holder);
			if (!original)
				BuildFallback(holder);

			if (!loggedSource)
			{
				loggedSource = true;
				ModLog.Info(original ? "Turntable beacon: using the game's beacon light" : "Turntable beacon: game beacon not found - using built-in model");
			}

			// Kopfüber: die Achse Sockel → Glas zeigt senkrecht nach unten (egal, wie das Original im Prefab gedreht ist)
			if (baseR != null && glassR != null)
			{
				var up = glassR.bounds.center - baseR.bounds.center;
				if (up.sqrMagnitude > 1e-6f)
					holder.rotation = Quaternion.FromToRotation(up.normalized, Vector3.down) * holder.rotation;
			}
			HangBelowMount(holder);

			// Rotor mit Lichtkegeln und blinkender Kugel in der Mitte des Glases, Drehachse = Lampenachse
			rotor = new GameObject("Rotor").transform;
			rotor.SetParent(holder, true);
			rotor.position = glassR != null ? glassR.bounds.center : transform.position + Vector3.down * 0.15f;
			rotor.rotation = Quaternion.identity;   // Lampenachse ist jetzt senkrecht
			rotorBase = rotor.localRotation;

			var ball = GameObject.CreatePrimitive(PrimitiveType.Sphere);
			ball.name = "Bulb";
			DestroyImmediate(ball.GetComponent<Collider>());
			ball.transform.SetParent(rotor, false);
			ball.transform.localScale = Vector3.one * (0.2f / SCALE);   // ~3,5 cm (Rotor sitzt im skalierten Halter)
			var br = ball.GetComponent<Renderer>();
			br.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
			blinkBall = br.material;
			owned.Add(blinkBall);
			blinkBall.color = new Color(1f, 0.75f, 0.3f);
			blinkBall.EnableKeyword("_EMISSION");
			blinkBall.SetColor("_EmissionColor", Color.black);

			beams = new[] { Beam(rotor, 0f), Beam(rotor, 180f) };

			var g = new GameObject("Glow");
			g.transform.SetParent(rotor, false);
			glow = g.AddComponent<Light>();
			glow.type = LightType.Point;
			glow.color = Amber;
			glow.range = 4f;
			glow.intensity = 1.2f;
			glow.shadows = LightShadows.None;

			SetLit(false);
		}

		// -------------------------------------------------
		// Original des Spiels: nur Sockel + Glas, alles andere (Spiegel-Einsatz, Lichter, Effekte) raus
		// -------------------------------------------------
		private bool BuildFromGame(Transform holder)
		{
			GameObject? copy = null;
			try
			{
				if (!gadgetTypeResolved)
				{
					gadgetTypeResolved = true;
					foreach (var t in typeof(TrainCar).Assembly.GetTypes())
						if (t.Name == "GadgetBeacon") { gadgetType = t; break; }
				}
				if (gadgetType == null)
					return false;

				Component? src = null;
				foreach (var o in Resources.FindObjectsOfTypeAll(gadgetType))
				{
					if (o is Component c && c != null) { src = c; break; }
				}
				if (src == null)
					return false;

				// inaktiv kopieren → keine Awake/Start der Spiel-Skripte
				var temp = new GameObject("PSR beacon temp");
				temp.SetActive(false);
				copy = Instantiate(src.gameObject, temp.transform, false);

				Strip<Behaviour>(copy);          // Skripte, Lichter, Lens-Flares, Animatoren
				foreach (var ps in copy.GetComponentsInChildren<ParticleSystem>(true))
					DestroyImmediate(ps);
				Strip<Joint>(copy);
				Strip<Collider>(copy);
				Strip<Rigidbody>(copy);

				// nur Sockel ("BeaconLight") und Glas ("BeaconLightGlass") behalten
				foreach (var r in copy.GetComponentsInChildren<Renderer>(true))
				{
					var mf = r.GetComponent<MeshFilter>();
					string mesh = mf != null && mf.sharedMesh != null ? mf.sharedMesh.name : "";
					if (mesh.IndexOf("Glass", System.StringComparison.OrdinalIgnoreCase) >= 0)
						glassR = r;
					else if (mesh.StartsWith("BeaconLight", System.StringComparison.OrdinalIgnoreCase) && mesh.IndexOf("Mech", System.StringComparison.OrdinalIgnoreCase) < 0)
						baseR = r;
					else
					{
						DestroyImmediate(r);
						if (mf != null)
							DestroyImmediate(mf);
					}
				}

				if (baseR == null || glassR == null)
				{
					Destroy(temp);
					baseR = glassR = null;
					return false;
				}

				copy.transform.SetParent(holder, false);
				copy.transform.localPosition = Vector3.zero;
				copy.transform.localRotation = Quaternion.identity;
				copy.transform.localScale = Vector3.one;
				copy.SetActive(true);
				Destroy(temp);

				baseR.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
				glassR.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

				// Originales Glasmaterial inklusive Shader, Texturen und Transparenz behalten.
				var orig = glassR.sharedMaterial;
				if (orig != null)
				{
					var glassMat = new Material(orig);
					owned.Add(glassMat);
					glassR.sharedMaterial = glassMat;
					ModLog.Info($"Beacon glass shader: {glassMat.shader.name}");
				}

				// Sockel innen schließen (das Original ist innen offen) – mit der Sockel-Textur
				CloseSocket(holder, baseR);

				return true;
			}
			catch (System.Exception ex)
			{
				ModLog.Warn($"Turntable beacon: copying the game's beacon failed ({ex.Message}) - using built-in model");
				baseR = glassR = null;
				if (copy != null)
					Destroy(copy);
				return false;
			}
		}

		/// <summary>Scheibe im Sockel (Maße des Original-Meshes: Oberkante ~4 cm, Glas Ø ~13 cm).</summary>
		private static void CloseSocket(Transform holder, Renderer socket)
		{
			var t = socket.transform;
			var center = t.TransformPoint(new Vector3(0f, 0.034f, 0f));
			float radius = (t.TransformPoint(new Vector3(0.072f, 0.034f, 0f)) - center).magnitude;
			var axis = (t.TransformPoint(new Vector3(0f, 1f, 0f)) - t.TransformPoint(Vector3.zero)).normalized;

			var disc = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
			disc.name = "SocketInside";
			DestroyImmediate(disc.GetComponent<Collider>());
			disc.transform.position = center;
			disc.transform.rotation = Quaternion.FromToRotation(Vector3.up, axis);
			disc.transform.localScale = new Vector3(radius * 2f, radius * 0.03f, radius * 2f);
			disc.transform.SetParent(holder, true);
			var r = disc.GetComponent<Renderer>();
			r.sharedMaterial = socket.sharedMaterial;
			r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
		}

		private static Texture? MainTexture(Material m)
		{
			if (m.HasProperty("_MainTex") && m.GetTexture("_MainTex") != null)
				return m.GetTexture("_MainTex");
			foreach (var name in m.GetTexturePropertyNames())
			{
				var t = m.GetTexture(name);
				if (t != null)
					return t;
			}
			return null;
		}

		/// <summary>Neues Material mit dem Standard-Shader (Vorlage: Unity-Grundkörper).</summary>
		private static Material NewStandardMaterial()
		{
			var tmp = GameObject.CreatePrimitive(PrimitiveType.Quad);
			var m = new Material(tmp.GetComponent<Renderer>().sharedMaterial);
			DestroyImmediate(tmp);
			return m;
		}

		private static void Strip<T>(GameObject go) where T : Component
		{
			var list = go.GetComponentsInChildren<T>(true);
			for (int i = list.Length - 1; i >= 0; i--)
			{
				if (list[i] != null && !(list[i] is Transform))
					DestroyImmediate(list[i]);
			}
		}

		// -------------------------------------------------
		// Nachbau: Sockel wie das Original, Glas-Mesh aus der DLL
		// -------------------------------------------------
		private void BuildFallback(Transform holder)
		{
			// Sockel: Maße des Original-Sockels (Ø 16 cm, 4 cm hoch), geschlossen
			baseR = Part(holder, PrimitiveType.Cylinder, "Socket", new Vector3(0f, 0.019f, 0f), new Vector3(0.163f, 0.021f, 0.163f));
			var socketMat = baseR.material;
			owned.Add(socketMat);
			socketMat.color = new Color(0.1f, 0.1f, 0.1f);

			var mesh = GlassMesh();
			Material glassMat;
			if (mesh != null)
			{
				var glass = new GameObject("Glass");
				glass.transform.SetParent(holder, false);
				glass.AddComponent<MeshFilter>().sharedMesh = mesh;
				glassR = glass.AddComponent<MeshRenderer>();
				glassMat = NewStandardMaterial();
				glassR.sharedMaterial = glassMat;
				glassR.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
			}
			else
			{
				glassR = Part(holder, PrimitiveType.Cylinder, "Glass", new Vector3(0f, 0.113f, 0f), new Vector3(0.13f, 0.073f, 0.13f));
				glassMat = glassR.material;
			}
			owned.Add(glassMat);
			MakeTransparent(glassMat, new Color(1f, 0.6f, 0.05f, 1f));
			glassMat.EnableKeyword("_EMISSION");
			glassMat.SetColor("_EmissionColor", Color.black);
			emissive.Add(glassMat);
		}

		/// <summary>Glas-Mesh aus der eingebetteten OBJ-Datei (Original-Maße des Spiels).</summary>
		private static Mesh? GlassMesh()
		{
			if (glassMesh != null)
				return glassMesh;

			try
			{
				using (var stream = typeof(TurntableBeaconLight).Assembly.GetManifestResourceStream("beacon.glass.obj"))
				{
					if (stream == null)
						return null;
					using (var reader = new System.IO.StreamReader(stream))
						glassMesh = ParseObj(reader.ReadToEnd());
				}
			}
			catch (System.Exception ex)
			{
				ModLog.Warn($"Turntable beacon: glass mesh invalid ({ex.Message})");
			}
			return glassMesh;
		}

		private static Mesh ParseObj(string text)
		{
			var pos = new List<Vector3>();
			var uv = new List<Vector2>();
			var outPos = new List<Vector3>();
			var outUv = new List<Vector2>();
			var tris = new List<int>();
			var inv = System.Globalization.CultureInfo.InvariantCulture;

			foreach (var raw in text.Split('\n'))
			{
				var line = raw.Trim();
				var p = line.Split((char[]?)null, System.StringSplitOptions.RemoveEmptyEntries);
				if (p.Length == 0)
					continue;

				if (p[0] == "v" && p.Length >= 4)
					// OBJ ist gegenüber Unity in X gespiegelt
					pos.Add(new Vector3(-float.Parse(p[1], inv), float.Parse(p[2], inv), float.Parse(p[3], inv)));
				else if (p[0] == "vt" && p.Length >= 3)
					uv.Add(new Vector2(float.Parse(p[1], inv), float.Parse(p[2], inv)));
				else if (p[0] == "f" && p.Length >= 4)
				{
					var face = new List<int>();
					for (int i = 1; i < p.Length; i++)
					{
						var idx = p[i].Split('/');
						int vi = int.Parse(idx[0], inv) - 1;
						int ti = idx.Length > 1 && idx[1].Length > 0 ? int.Parse(idx[1], inv) - 1 : -1;
						outPos.Add(pos[vi]);
						outUv.Add(ti >= 0 && ti < uv.Count ? uv[ti] : Vector2.zero);
						face.Add(outPos.Count - 1);
					}
					// Fächer; Reihenfolge umgedreht wegen der Spiegelung
					for (int i = 1; i + 1 < face.Count; i++)
					{
						tris.Add(face[0]);
						tris.Add(face[i + 1]);
						tris.Add(face[i]);
					}
				}
			}

			var mesh = new Mesh { name = "PSR BeaconLightGlass" };
			mesh.SetVertices(outPos);
			mesh.SetUVs(0, outUv);
			mesh.SetTriangles(tris, 0);
			mesh.RecalculateNormals();
			mesh.RecalculateBounds();
			return mesh;
		}

		// -------------------------------------------------
		// Hilfen
		// -------------------------------------------------
		/// <summary>Modell so verschieben, dass seine Oberkante (der Sockel) genau am Montagepunkt sitzt.</summary>
		private void HangBelowMount(Transform holder)
		{
			var rs = holder.GetComponentsInChildren<Renderer>(true);
			if (rs.Length == 0)
				return;
			var b = rs[0].bounds;
			for (int i = 1; i < rs.Length; i++)
				b.Encapsulate(rs[i].bounds);
			float top = b.max.y - transform.position.y;
			holder.localPosition -= new Vector3(0f, top, 0f);
		}

		/// <summary>Standard-Shader auf "Transparent" stellen (wie im Material-Inspektor).</summary>
		private static void MakeTransparent(Material m, Color color)
		{
			m.SetFloat("_Mode", 3f);
			m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.One);
			m.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
			m.SetInt("_ZWrite", 0);
			m.DisableKeyword("_ALPHATEST_ON");
			m.DisableKeyword("_ALPHABLEND_ON");
			m.EnableKeyword("_ALPHAPREMULTIPLY_ON");
			m.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
			m.SetFloat("_Glossiness", 0.9f);
			m.color = color;
		}

		private static Renderer Part(Transform parent, PrimitiveType type, string name, Vector3 pos, Vector3 scale)
		{
			var go = GameObject.CreatePrimitive(type);
			go.name = name;
			var col = go.GetComponent<Collider>();
			if (col != null)
				DestroyImmediate(col);
			go.transform.SetParent(parent, false);
			go.transform.localPosition = pos;
			go.transform.localScale = scale;
			var r = go.GetComponent<Renderer>();
			r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
			return r;
		}

		private static Light Beam(Transform parent, float yaw)
		{
			var go = new GameObject("Beam");
			go.transform.SetParent(parent, false);
			go.transform.localRotation = Quaternion.Euler(0f, yaw, 0f);
			var l = go.AddComponent<Light>();
			l.type = LightType.Spot;
			l.color = Amber;
			l.spotAngle = 30f;
			l.range = 45f;
			l.intensity = 4f;
			l.shadows = LightShadows.None;
			return l;
		}

		private void SetLit(bool on)
		{
			lit = on;
			foreach (var b in beams)
				if (b != null)
					b.enabled = on;
			if (glow != null)
				glow.enabled = on;
			if (!on)
			{
				foreach (var m in emissive)
					if (m != null) m.SetColor("_EmissionColor", Color.black);
				if (blinkBall != null)
					blinkBall.SetColor("_EmissionColor", Color.black);
			}
		}

		private void Update()
		{
			var c = tc;
			if (c == null || c.turntable == null)
			{
				Destroy(gameObject);   // Welt entladen / Drehscheibe weg
				return;
			}

			// mit der Drehscheibe mitgehen (steht frei in der Szene, immer senkrecht)
			transform.position = c.turntable.transform.position + Vector3.up * TurntableBeacon.HEIGHT;

			// Fährt sie selbst? Drehung ja, Schieben nein (danach selbsttätig zum Gleis = wieder an)
			float y = c.turntable.currentYRotation;
			bool moved = !float.IsNaN(lastY) && Mathf.Abs(TurntableRailTrack.AngleRangeNeg180To180(y - lastY)) > 0.0005f;
			lastY = y;

			bool pushing = pushPos(c) != 0f || pushNeg(c) != 0f;
			if (pushing)
				litUntil = 0f;
			else if (moved)
				litUntil = Time.time + AFTERGLOW;

			bool want = Time.time < litUntil;
			if (want != lit)
				SetLit(want);
			if (!lit || rotor == null)
				return;

			angle = (angle + 360f * TURNS_PER_SECOND * Time.deltaTime) % 360f;
			rotor.localRotation = rotorBase * Quaternion.AngleAxis(angle, Vector3.up);

			// Blitz, wenn ein Lichtkegel zum Spieler zeigt (zwei Kegel → zweimal pro Umdrehung)
			float flash = 0f;
			var cam = PlayerManager.PlayerCamera;
			if (cam != null && beams.Length > 0 && beams[0] != null)
			{
				var toCam = cam.transform.position - rotor.position;
				toCam.y = 0f;
				var fwd = beams[0].transform.forward;
				fwd.y = 0f;
				if (toCam.sqrMagnitude > 0.01f && fwd.sqrMagnitude > 0.01f)
					flash = Mathf.Pow(Mathf.Abs(Vector3.Dot(fwd.normalized, toCam.normalized)), 16f);
			}

			var e = Amber * (0.4f + 4f * flash);
			foreach (var m in emissive)
				if (m != null) m.SetColor("_EmissionColor", e);
			if (blinkBall != null)
				blinkBall.SetColor("_EmissionColor", new Color(1f, 0.75f, 0.3f) * (0.3f + 6f * flash));
		}

		private void OnDestroy()
		{
			foreach (var m in owned)
				if (m != null)
					Destroy(m);
		}
	}
}
