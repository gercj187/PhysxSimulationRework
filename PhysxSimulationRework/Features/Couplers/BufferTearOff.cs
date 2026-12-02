using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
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
	/// Puffer reißen ab: Bricht eine Kupplung, wird an BEIDEN beteiligten Wagen für jeden Puffer an diesem Ende
	/// einzeln gewürfelt (25 %). Ein abgerissener Puffer wird unsichtbar und fällt als eigenes Physik-Teil
	/// herunter (siehe <see cref="PartDebris"/>). Die Pufferfedern dieser Mod lassen ein Wagenende mit
	/// abgerissenem Puffer aus (sonst gäbe es unsichtbare Pufferkräfte).
	///
	/// Zurück kommen die Puffer, wenn der Wagen repariert wird (Zustand besser als beim Abreißen – gleiche
	/// Schwelle wie bei den gebrochenen Ketten) oder beim Laden (nicht gespeichert).
	///
	/// Multiplayer: Der Host würfelt und schickt je Wagen eine Bitmaske der abgerissenen Puffer
	/// (auch an später Beitretende). Wohin die Puffer fallen, rechnet jeder Rechner selbst.
	/// Bits: 0 = vorne links, 1 = vorne rechts, 2 = hinten links, 3 = hinten rechts.
	/// </summary>
	internal static class BufferTearOff
	{
		private const float CHANCE = 0.25f;
		private const float BUFFER_MASS = 250f;   // kg
		private const float CHECK_INTERVAL = 0.5f;
		private const float MAX_DISTANCE = 3f;    // Puffer höchstens so weit von der Kupplung

		private const int FL = 1, FR = 2, RL = 4, RR = 8;

		private static readonly System.Random rng = new System.Random();

		// ---- Host ----
		private static readonly Dictionary<string, int> hostTorn = new Dictionary<string, int>();
		private static readonly Dictionary<string, float> damageAtTear = new Dictionary<string, float>();

		// ---- lokal ----
		private sealed class Torn
		{
			public TrainCar car = null!;
			public string key = "";
			public int mask;
			public readonly Dictionary<int, PartDebris.Piece> pieces = new Dictionary<int, PartDebris.Piece>();
			// gemeinsames Hülsen-Modell aller Puffer (Original-Wagen): Original-Meshes zum Zurücksetzen
			public readonly Dictionary<MeshFilter, Mesh> originalMeshes = new Dictionary<MeshFilter, Mesh>();
			public readonly List<Mesh> createdMeshes = new List<Mesh>();
		}

		private struct Pending
		{
			public string key;
			public int mask;
			public bool fly;
			public float since;
		}

		private static readonly Dictionary<TrainCar, Torn> applied = new Dictionary<TrainCar, Torn>();
		private static readonly Dictionary<string, Torn> byKey = new Dictionary<string, Torn>();
		private static readonly List<Pending> pending = new List<Pending>();
		private static float checkTimer;

		// =================================================
		// Abfrage (Pufferfedern)
		// =================================================
		/// <summary>Fehlt an diesem Wagenende ein Puffer?</summary>
		internal static bool IsTorn(Coupler? coupler)
		{
			if (coupler == null || coupler.train == null || byKey.Count == 0)
				return false;
			if (!byKey.TryGetValue(Cars.Key(coupler.train), out var torn))
				return false;
			int endBits = coupler.isFrontCoupler ? (FL | FR) : (RL | RR);
			return (torn.mask & endBits) != 0;
		}

		/// <summary>
		/// Darf diese Kette fest (kurz) gekuppelt werden? Nein, wenn an einem der beiden Wagenenden dieser
		/// Kupplung ein Puffer fehlt.
		/// </summary>
		internal static bool BlocksTightening(ChainCouplerInteraction chain)
		{
			if (chain == null || byKey.Count == 0)
				return false;
			var car = TrainCar.Resolve(chain.gameObject);
			if (car == null)
				return false;
			var coupler = car.frontCoupler != null && car.frontCoupler.ChainScript == chain ? car.frontCoupler
				: car.rearCoupler != null && car.rearCoupler.ChainScript == chain ? car.rearCoupler : null;
			if (coupler == null)
				return false;
			return IsTorn(coupler) || IsTorn(coupler.coupledTo);
		}

		/// <summary>Host: fest gekuppelte Enden mit fehlendem Puffer lose drehen (z. B. per Fernsteuerung gekuppelt).</summary>
		private static void EnforceLoose(Torn torn)
		{
			var car = torn.car;
			if (car == null)
				return;
			if ((torn.mask & (FL | FR)) != 0)
				LoosenIfTight(car.frontCoupler);
			if ((torn.mask & (RL | RR)) != 0)
				LoosenIfTight(car.rearCoupler);
		}

		private static void LoosenIfTight(Coupler? coupler)
		{
			if (coupler == null || !coupler.IsCoupled())
				return;
			var other = coupler.coupledTo;
			bool tight = coupler.state == ChainCouplerInteraction.State.Attached_Tight
				|| (other != null && other.state == ChainCouplerInteraction.State.Attached_Tight);
			if (!tight)
				return;
			ChainLoosening.Loosen(coupler, Cars.ChainOwner(coupler));
			if (ModLog.CouplerOn)
				ModLog.Coupler($"Coupling set loose - buffer missing | car={coupler.train?.ID}");
		}

		// =================================================
		// Host: Kupplungsbruch
		// =================================================
		internal static void OnCouplerBroken(Coupler? a, Coupler? b)
		{
			if (!Main.Enabled || !Main.Active.enableBufferTearOff || !Net.IsAuthority)
				return;

			Roll(a);
			if (b != null && b != a)
				Roll(b);
		}

		private static void Roll(Coupler? coupler)
		{
			if (coupler == null || coupler.train == null)
				return;

			var car = coupler.train;
			int left = coupler.isFrontCoupler ? FL : RL;
			int right = coupler.isFrontCoupler ? FR : RR;

			int add = 0;
			if (rng.NextDouble() < CHANCE) add |= left;
			if (rng.NextDouble() < CHANCE) add |= right;
			if (add == 0)
				return;

			string key = Cars.Key(car);
			hostTorn.TryGetValue(key, out int mask);
			if ((mask | add) == mask)
				return;
			mask |= add;
			hostTorn[key] = mask;
			if (!damageAtTear.ContainsKey(key))
				damageAtTear[key] = Cars.Damage01(car);

			if (ModLog.CouplerOn)
				ModLog.Coupler($"Buffer torn off | car={car.ID} | {Describe(add)}");

			Net.BroadcastBufferTear(key, mask);
			Apply(car, key, mask, fly: true);
		}

		private static string Describe(int bits)
		{
			var sb = new StringBuilder();
			if ((bits & FL) != 0) sb.Append("front-left ");
			if ((bits & FR) != 0) sb.Append("front-right ");
			if ((bits & RL) != 0) sb.Append("rear-left ");
			if ((bits & RR) != 0) sb.Append("rear-right ");
			return sb.ToString().Trim();
		}

		// =================================================
		// Client / Snapshot
		// =================================================
		internal static void ApplyRemote(string key, int mask) =>
			pending.Add(new Pending { key = key, mask = mask, fly = true, since = Time.unscaledTime });

		internal static void ApplySnapshot(string data)
		{
			if (string.IsNullOrEmpty(data))
				return;
			foreach (var entry in data.Split('|'))
			{
				int sep = entry.LastIndexOf(':');
				if (sep <= 0 || !int.TryParse(entry.Substring(sep + 1), out int mask))
					continue;
				pending.Add(new Pending { key = entry.Substring(0, sep), mask = mask, fly = false, since = Time.unscaledTime });
			}
		}

		internal static string Snapshot()
		{
			var sb = new StringBuilder();
			foreach (var pair in hostTorn)
			{
				if (sb.Length > 0)
					sb.Append('|');
				sb.Append(pair.Key).Append(':').Append(pair.Value);
			}
			return sb.ToString();
		}

		// =================================================
		// Runner, jedes Frame
		// =================================================
		private static readonly List<TrainCar> finished = new List<TrainCar>();
		private static readonly List<Pending> keep = new List<Pending>();
		private static readonly Dictionary<string, TrainCar> carsByKey = new Dictionary<string, TrainCar>();

		internal static void Tick()
		{
			if (pending.Count > 0)
				ProcessPending();

			checkTimer += Time.deltaTime;
			if (checkTimer < CHECK_INTERVAL || applied.Count == 0)
				return;
			checkTimer = 0f;

			var s = Main.Active;
			float threshold = Mathf.Max(0.0001f, s.chainRepairThreshold / 100f);

			finished.Clear();
			foreach (var pair in applied)
			{
				var car = pair.Key;
				var torn = pair.Value;
				if (car == null)
				{
					finished.Add(car!);
					continue;
				}

				foreach (var piece in torn.pieces.Values)
					PartDebris.Maintain(piece);

				if (Net.IsAuthority)
					EnforceLoose(torn);

				// Host: repariert? (Zustand mindestens um die Ketten-Schwelle besser als beim Abreißen)
				if (Net.IsAuthority && damageAtTear.TryGetValue(torn.key, out float worst))
				{
					float damage = Cars.Damage01(car);
					if (damage > worst)
						damageAtTear[torn.key] = damage;
					else if (worst - damage >= threshold)
					{
						finished.Add(car);
						Net.BroadcastBufferTear(torn.key, 0);
						if (ModLog.CouplerOn)
							ModLog.Coupler($"Buffers REPAIRED | car={(string.IsNullOrEmpty(car.ID) ? torn.key : car.ID)}");
					}
				}
			}

			foreach (var car in finished)
			{
				if (applied.TryGetValue(car, out var torn))
				{
					Restore(torn);
					hostTorn.Remove(torn.key);
					damageAtTear.Remove(torn.key);
					byKey.Remove(torn.key);
				}
				applied.Remove(car);
			}
		}

		private static void ProcessPending()
		{
			carsByKey.Clear();
			foreach (var car in Cars.All)
				if (car != null)
					carsByKey[Cars.Key(car)] = car;

			keep.Clear();
			float now = Time.unscaledTime;
			foreach (var p in pending)
			{
				if (!carsByKey.TryGetValue(p.key, out var car))
				{
					if (now - p.since < 10f)
						keep.Add(p);
					continue;
				}

				if (p.mask == 0)
				{
					// vom Host repariert
					if (applied.TryGetValue(car, out var torn))
					{
						Restore(torn);
						applied.Remove(car);
						byKey.Remove(torn.key);
					}
					continue;
				}

				Apply(car, p.key, p.mask, p.fly);
			}
			pending.Clear();
			pending.AddRange(keep);
		}

		// =================================================
		// Abreißen (auf jedem Rechner)
		// =================================================
		private static void Apply(TrainCar car, string key, int mask, bool fly)
		{
			if (!applied.TryGetValue(car, out var torn))
			{
				torn = new Torn { car = car, key = key };
				applied[car] = torn;
				byKey[key] = torn;
			}

			foreach (int bit in new[] { FL, FR, RL, RR })
			{
				if ((mask & bit) == 0 || (torn.mask & bit) != 0)
					continue;
				torn.mask |= bit;

				var buffer = FindBuffer(car, bit);
				if (buffer == null)
				{
					if (ModLog.CouplerOn)
						ModLog.Coupler($"Buffer {Describe(bit)} of {car.ID}: not found{Candidates(car, bit)}");
					continue;
				}

				if (ModLog.CouplerOn)
					ModLog.Coupler($"Buffer {Describe(bit)} of {car.ID}: using '{Path(buffer, car.transform)}', debris layer {LayerMask.LayerToName(PartDebris.GroundLayer(car))}");

				try
				{
					var stem = FindStem(car, buffer);
					GameObject? cut = null;
					if (stem == null)
						cut = CutCombinedStem(car, torn, buffer);   // Original-Wagen: ein Modell für alle Hülsen

					if (ModLog.CouplerOn)
						ModLog.Coupler(stem != null
							? $"Buffer {Describe(bit)} of {car.ID}: stem '{Path(stem, car.transform)}'"
							: cut != null
								? $"Buffer {Describe(bit)} of {car.ID}: stem cut out of the shared buffer stem model"
								: $"Buffer {Describe(bit)} of {car.ID}: no buffer stem found{StemCandidates(car)}");

					var sources = stem != null ? new[] { buffer, stem } : cut != null ? new[] { buffer, cut.transform } : new[] { buffer };
					var piece = PartDebris.Spawn(car, sources, $"PSR_BufferDebris_{car.ID}_{bit}", BUFFER_MASS, -1, fly);
					if (cut != null)
						UnityEngine.Object.Destroy(cut);   // nur Vorlage für die Kopie
					if (piece != null)
						torn.pieces[bit] = piece;
					else if (ModLog.CouplerOn)
						ModLog.Coupler($"Buffer {Describe(bit)} of {car.ID} ('{buffer.name}'): nothing visible");
				}
				catch (Exception ex)
				{
					ModLog.Warn($"Tearing off buffer of {car.ID} failed: {ex.Message}");
				}
			}
		}

		private static void Restore(Torn torn)
		{
			foreach (var piece in torn.pieces.Values)
				PartDebris.Destroy(piece);
			torn.pieces.Clear();
			torn.mask = 0;

			foreach (var pair in torn.originalMeshes)
				if (pair.Key != null)
					pair.Key.sharedMesh = pair.Value;
			torn.originalMeshes.Clear();
			foreach (var m in torn.createdMeshes)
				if (m != null)
					UnityEngine.Object.Destroy(m);
			torn.createdMeshes.Clear();
		}

		// -------------------------------------------------
		// Gemeinsames Hülsen-Modell ([buffers]/BufferStems der Original-Wagen): Die Dreiecke der Hülse an
		// diesem Puffer werden aus dem Modell herausgeschnitten (eigene Kopie des Meshes) und bilden die Vorlage
		// für das herunterfallende Teil. Geht nur, wenn das Mesh lesbar ist.
		// -------------------------------------------------
		private static readonly HashSet<string> unreadableLogged = new HashSet<string>();

		/// <summary>Neues Mesh nur aus den angegebenen Dreiecken (nur deren Punkte → richtige Größe für den Collider).</summary>
		private static Mesh ExtractMesh(Mesh src, Vector3[] verts, List<int>[] tris)
		{
			var normals = src.normals;
			var tangents = src.tangents;
			var uv = src.uv;
			var uv2 = src.uv2;
			var colors = src.colors;

			var map = new Dictionary<int, int>();
			var nv = new List<Vector3>();
			var nn = new List<Vector3>();
			var nt = new List<Vector4>();
			var nu = new List<Vector2>();
			var nu2 = new List<Vector2>();
			var nc = new List<Color>();
			var newTris = new List<int>[tris.Length];

			for (int sm = 0; sm < tris.Length; sm++)
			{
				newTris[sm] = new List<int>(tris[sm].Count);
				foreach (int i in tris[sm])
				{
					if (!map.TryGetValue(i, out int j))
					{
						j = nv.Count;
						map[i] = j;
						nv.Add(verts[i]);
						if (normals.Length == verts.Length) nn.Add(normals[i]);
						if (tangents.Length == verts.Length) nt.Add(tangents[i]);
						if (uv.Length == verts.Length) nu.Add(uv[i]);
						if (uv2.Length == verts.Length) nu2.Add(uv2[i]);
						if (colors.Length == verts.Length) nc.Add(colors[i]);
					}
					newTris[sm].Add(j);
				}
			}

			var m = new Mesh { name = src.name + "_PSRpiece" };
			if (nv.Count > 65000)
				m.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
			m.SetVertices(nv);
			if (nn.Count == nv.Count) m.SetNormals(nn);
			if (nt.Count == nv.Count) m.SetTangents(nt);
			if (nu.Count == nv.Count) m.SetUVs(0, nu);
			if (nu2.Count == nv.Count) m.SetUVs(1, nu2);
			if (nc.Count == nv.Count) m.SetColors(nc);
			m.subMeshCount = tris.Length;
			for (int sm = 0; sm < tris.Length; sm++)
				m.SetTriangles(newTris[sm], sm);
			m.RecalculateBounds();
			return m;
		}

		private static GameObject? CutCombinedStem(TrainCar car, Torn torn, Transform buffer)
		{
			Transform? stems = null;
			foreach (var t in car.GetComponentsInChildren<Transform>(true))
			{
				if (t.name.IndexOf("stem", StringComparison.OrdinalIgnoreCase) >= 0 && t.GetComponentInChildren<MeshFilter>(true) != null)
				{
					stems = t;
					break;
				}
			}
			if (stems == null)
				return null;

			var carT = car.transform;
			Vector3 b = carT.InverseTransformPoint(buffer.position);

			GameObject? template = null;
			int bestCount = 0;

			foreach (var mf in stems.GetComponentsInChildren<MeshFilter>(true))
			{
				var mesh = mf.sharedMesh;
				if (mesh == null)
					continue;
				if (!mesh.isReadable)
				{
					if (unreadableLogged.Add(mesh.name))
						ModLog.Warn($"Buffer stems: mesh '{mesh.name}' is not readable - stems stay on the car");
					continue;
				}

				var verts = mesh.vertices;
				var mt = mf.transform;
				var keepTris = new List<int>[mesh.subMeshCount];
				var cutTris = new List<int>[mesh.subMeshCount];
				int cutCount = 0;

				for (int sm = 0; sm < mesh.subMeshCount; sm++)
				{
					var tris = mesh.GetTriangles(sm);
					keepTris[sm] = new List<int>(tris.Length);
					cutTris[sm] = new List<int>();
					for (int i = 0; i + 2 < tris.Length; i += 3)
					{
						Vector3 c = (verts[tris[i]] + verts[tris[i + 1]] + verts[tris[i + 2]]) / 3f;
						Vector3 lc = carT.InverseTransformPoint(mt.TransformPoint(c));
						bool mine = Mathf.Sign(lc.x) == Mathf.Sign(b.x) && Mathf.Abs(lc.x) > 0.15f
							&& Mathf.Sign(lc.z) == Mathf.Sign(b.z) && Mathf.Abs(lc.x - b.x) < 0.5f
							&& Mathf.Abs(lc.z) > Mathf.Abs(b.z) - 1.2f;
						var list = mine ? cutTris[sm] : keepTris[sm];
						list.Add(tris[i]); list.Add(tris[i + 1]); list.Add(tris[i + 2]);
						if (mine) cutCount++;
					}
				}

				if (cutCount == 0)
					continue;

				// Rest bleibt am Wagen (Kopie des Meshes, das Original wird gemerkt)
				var rest = UnityEngine.Object.Instantiate(mesh);
				rest.name = mesh.name + "_PSR";
				for (int sm = 0; sm < mesh.subMeshCount; sm++)
					rest.SetTriangles(keepTris[sm], sm);
				torn.createdMeshes.Add(rest);
				if (!torn.originalMeshes.ContainsKey(mf))
					torn.originalMeshes[mf] = mesh;
				mf.sharedMesh = rest;

				// größtes Stück (höchste Detailstufe) als Vorlage für die Kopie
				if (cutCount > bestCount)
				{
					var piece = ExtractMesh(mesh, verts, cutTris);
					torn.createdMeshes.Add(piece);

					if (template != null)
						UnityEngine.Object.Destroy(template);
					template = new GameObject("PSR_StemPiece");
					template.transform.SetParent(mt, false);
					template.AddComponent<MeshFilter>().sharedMesh = piece;
					var mr = template.AddComponent<MeshRenderer>();
					var src = mf.GetComponent<MeshRenderer>();
					if (src != null)
						mr.sharedMaterials = src.sharedMaterials;
					bestCount = cutCount;
				}
			}

			// Kopie entsteht am Puffer → Vorlage dorthin, ohne ihre Lage im Raum zu ändern
			return template;
		}

		/// <summary>
		/// Sichtbares Puffer-Teil an diesem Ende und auf dieser Seite: oberstes Objekt, dessen Name mit
		/// "Buffer" beginnt (z. B. [coupler_rig_front]/Buffer_FL), das etwas Sichtbares enthält und nahe der
		/// Kupplung liegt. Links/rechts aus Sicht des Wagens (lokales x).
		/// </summary>
		private static Type? controllerType;
		private static bool controllerLooked;

		/// <summary>Puffer-Modell aus dem TrainBufferController dieses Endes (bufferModelLeft/Right).</summary>
		private static Transform? FromController(TrainCar car, Coupler coupler, bool left)
		{
			if (!controllerLooked)
			{
				controllerLooked = true;
				controllerType = HarmonyLib.AccessTools.TypeByName("TrainBufferController");
			}
			if (controllerType == null)
				return null;

			Component? best = null;
			float bestDist = float.MaxValue;
			foreach (var c in car.GetComponentsInChildren(controllerType, true))
			{
				float d = (c.transform.position - coupler.transform.position).sqrMagnitude;
				if (d < bestDist) { bestDist = d; best = c; }
			}
			if (best == null || bestDist > MAX_DISTANCE * MAX_DISTANCE)
				return null;

			object? v = HarmonyLib.Traverse.Create(best).Field(left ? "bufferModelLeft" : "bufferModelRight").GetValue();
			return v is GameObject go ? go.transform : (v as Component)?.transform;
		}

		private static Transform? FindBuffer(TrainCar car, int bit)
		{
			bool front = bit == FL || bit == FR;
			bool left = bit == FL || bit == RL;
			var coupler = front ? car.frontCoupler : car.rearCoupler;
			if (coupler == null)
				return null;

			// 1) das Spiel kennt die Puffer-Modelle selbst (Original-Wagen und CCL)
			var model = FromController(car, coupler, left);
			if (model != null && model.GetComponentInChildren<Renderer>(true) != null)
				return model;

			// 2) sonst per Namen (z. B. [coupler_rig_front]/Buffer_FL)

			var carT = car.transform;
			float couplerZ = carT.InverseTransformPoint(coupler.transform.position).z;

			Transform? best = null;
			float bestDist = float.MaxValue;
			foreach (var t in car.GetComponentsInChildren<Transform>(true))
			{
				if (!t.name.StartsWith("buffer", StringComparison.OrdinalIgnoreCase))
					continue;
				if (t.parent != null && t.parent.name.StartsWith("buffer", StringComparison.OrdinalIgnoreCase))
					continue;   // nur das oberste Puffer-Objekt
				if (t.GetComponentInChildren<Renderer>(true) == null)
					continue;
				if (t.GetComponentInParent<Bogie>() != null)
					continue;

				Vector3 local = carT.InverseTransformPoint(t.position);
				if (Mathf.Sign(local.z) != Mathf.Sign(couplerZ) || Mathf.Abs(local.x) < 0.05f)
					continue;
				if ((local.x < 0f) != left)
					continue;

				float d = Vector3.Distance(t.position, coupler.transform.position);
				if (d > MAX_DISTANCE || d >= bestDist)
					continue;
				best = t;
				bestDist = d;
			}
			return best;
		}

		private const float STEM_MAX_DISTANCE = 1.2f;   // m vom Puffer

		/// <summary>
		/// Pufferhülse (BufferStem) zu diesem Puffer: oberstes sichtbares Objekt mit "stem" im Namen, das
		/// nicht zum Puffer selbst gehört und ihm am nächsten liegt (höchstens 1,2 m).
		/// </summary>
		private static Transform? FindStem(TrainCar car, Transform buffer)
		{
			Transform? best = null;
			float bestDist = STEM_MAX_DISTANCE;
			Vector3 bp = buffer.position;
			foreach (var t in car.GetComponentsInChildren<Transform>(true))
			{
				if (t.name.IndexOf("stem", StringComparison.OrdinalIgnoreCase) < 0)
					continue;
				if (t.parent != null && t.parent.name.IndexOf("stem", StringComparison.OrdinalIgnoreCase) >= 0)
					continue;   // nur das oberste
				if (t == buffer || t.IsChildOf(buffer) || buffer.IsChildOf(t))
					continue;
				if (t.GetComponentInChildren<Renderer>(true) == null)
					continue;

				// ein gemeinsames Modell für beide Seiten (Mitte des Wagens) nicht – sonst verschwänden alle Hülsen
				Vector3 c = StemCenter(t);
				if (Mathf.Abs(car.transform.InverseTransformPoint(c).x) < 0.3f)
					continue;

				float d = Vector3.Distance(c, bp);
				if (d < bestDist)
				{
					bestDist = d;
					best = t;
				}
			}
			return best;
		}

		/// <summary>Mitte des Sichtbaren (Pivot liegt bei manchen Modellen in der Wagenmitte).</summary>
		private static Vector3 StemCenter(Transform t)
		{
			var r = t.GetComponentInChildren<Renderer>(true);
			return r != null ? r.bounds.center : t.position;
		}

		private static string StemCandidates(TrainCar car)
		{
			var sb = new StringBuilder();
			int n = 0;
			foreach (var t in car.GetComponentsInChildren<Transform>(true))
			{
				if (t.name.IndexOf("stem", StringComparison.OrdinalIgnoreCase) < 0)
					continue;
				Vector3 local = car.transform.InverseTransformPoint(StemCenter(t));
				sb.Append("\n   ").Append(Path(t, car.transform)).Append($" (x {local.x:0.00}, z {local.z:0.00})");
				if (++n >= 12) break;
			}
			return n > 0 ? sb.ToString() : " (no object named *stem*)";
		}

		/// <summary>Debug: alle Objekte mit "buffer" im Namen (Lage im Wagen, Abstand zur Kupplung).</summary>
		private static string Candidates(TrainCar car, int bit)
		{
			var coupler = (bit == FL || bit == FR) ? car.frontCoupler : car.rearCoupler;
			var sb = new StringBuilder();
			int n = 0;
			foreach (var t in car.GetComponentsInChildren<Transform>(true))
			{
				if (t.name.IndexOf("buffer", StringComparison.OrdinalIgnoreCase) < 0)
					continue;
				Vector3 local = car.transform.InverseTransformPoint(t.position);
				float d = coupler != null ? Vector3.Distance(t.position, coupler.transform.position) : -1f;
				sb.Append("\n   ").Append(Path(t, car.transform))
					.Append($" (x {local.x:0.00}, z {local.z:0.00}, {d:0.0} m from coupler, renderer {(t.GetComponentInChildren<Renderer>(true) != null ? "yes" : "no")})");
				if (++n >= 20) break;
			}
			if (coupler != null)
				sb.Append($"\n   coupler at z {car.transform.InverseTransformPoint(coupler.transform.position).z:0.00}");
			return n > 0 ? sb.ToString() : " (no object named *buffer*)";
		}

		private static string Path(Transform t, Transform root)
		{
			var parts = new List<string>();
			for (var a = t; a != null; a = a.parent)
			{
				parts.Add(a.name);
				if (a == root) break;
			}
			parts.Reverse();
			return string.Join("/", parts);
		}

		internal static void Clear()
		{
			foreach (var torn in applied.Values)
				Restore(torn);
			applied.Clear();
			byKey.Clear();
			pending.Clear();
			hostTorn.Clear();
			damageAtTear.Clear();
			carsByKey.Clear();
		}
	}

	/// <summary>Fehlt an einem Ende ein Puffer, lässt sich die Kupplung dort nicht mehr fest (kurz) drehen.</summary>
	[HarmonyPatch(typeof(ChainCouplerInteraction), "OnScrewButtonUsed")]
	internal static class BufferTearOff_Screw_Patch
	{
		private static bool Prefix(ChainCouplerInteraction __instance)
		{
			if (!Main.Enabled || ChainLoosening.Bypass || __instance == null)
				return true;
			// nur das Festdrehen sperren, Lösen bleibt möglich
			if (__instance.CurrentState != ChainCouplerInteraction.State.Attached_Loose)
				return true;
			if (!BufferTearOff.BlocksTightening(__instance))
				return true;
			if (ModLog.CouplerOn)
				ModLog.Coupler("Tightening refused - buffer missing at this coupling");
			return false;
		}
	}
}
