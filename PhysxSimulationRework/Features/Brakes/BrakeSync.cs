using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using DV.Simulation.Brake;
using HarmonyLib;
using PhysxSimulationRework.BrakeModel.Patches;
using PhysxSimulationRework.BrakeModel.Sim;
using UnityEngine;

namespace PhysxSimulationRework
{
	/// <summary>
	/// Multiplayer: Bremsluft 1:1 vom Host.
	///
	/// Nur der Host rechnet die Bremse (PSR-Luftmodell inkl. Störungen, Undichtheit, Kompressorverzögerung –
	/// oder die Spiel-Bremse, wenn das Modell aus ist). Er schickt alle 0,1 s die geänderten Werte jedes Wagens:
	/// Leitung, Zylinder, Hilfsluft-/Steuer-/Hauptluftbehälter, Bremsfaktor, Bremskraft je kg (Gestänge,
	/// Festhalten), Bremstemperatur, Luftströme fürs Geräusch, Kompressor und Zischen an den Schlauchenden.
	///
	/// Beim Client rechnet die Spiel-Bremse dann gar nicht mehr selbst (Kompressor, Führerbremsventil,
	/// Steuerventile, Undichtheit, Hauptluftausgleich, Bremsfaktor und Hitze stehen still). Er übernimmt nur die
	/// Werte des Hosts; daraus zeigt das Spiel Anzeigen und spielt Geräusche. Damit bremst jeder Wagen beim
	/// Client exakt wie beim Host – auch mit Störung. Bedienung (Bremshebel, Lösezug, Hähne, Handbremse)
	/// überträgt die Multiplayer-Mod an den Host.
	/// </summary>
	internal static class BrakeSync
	{
		private const float SEND_INTERVAL = 0.1f;
		private const int PER_PACKET = 24;

		// Werte je Wagen
		private const int SET_PIPE = 0, PIPE = 1, CYL = 2, AUX = 3, CTRL = 4, MAIN = 5, FORCE = 6,
			PIPE_FLOW = 7, EXHAUST = 8, COMP_RATE = 9, COMP_ON = 10, FRONT_HOSE = 11, REAR_HOSE = 12,
			FACTOR = 13, UNAFFECTED = 14, TEMP = 15, COUNT = 16;

		// Ab welcher Änderung neu gesendet wird
		private static readonly float[] threshold =
		{
			0.003f, 0.003f, 0.003f, 0.003f, 0.003f, 0.005f, 0.002f,
			0.02f, 0.02f, 0.02f, 0.5f, 0.02f, 0.02f,
			0.002f, 0.002f, 0.5f
		};

		private static readonly AccessTools.FieldRef<BrakeSystem, float> mainUnsmoothed = CarAir.MainReservoirUnsmoothed;

		// =================================================
		// Host
		// =================================================
		private static readonly Dictionary<string, float[]> lastSent = new Dictionary<string, float[]>();
		private static readonly float[] sample = new float[COUNT];
		private static readonly StringBuilder sb = new StringBuilder(4096);
		private static float sendTimer;
		private static float nextHostPrune;
		private static bool wasHosting;

		/// <summary>Runner, jedes Frame.</summary>
		internal static void Tick()
		{
			if (Net.CanSendAsHost)
			{
				wasHosting = true;
				sendTimer += Time.unscaledDeltaTime;
				if (sendTimer >= SEND_INTERVAL)
				{
					sendTimer = 0f;
					SendChanges();
				}

				if (Time.unscaledTime >= nextHostPrune)
				{
					nextHostPrune = Time.unscaledTime + 30f;
					PruneSent();
				}
			}
			else if (wasHosting)
			{
				wasHosting = false;
				lastSent.Clear();
			}

			if (Net.IsClient)
				ClientTick();
			else if (states.Count > 0)
				Clear();
		}

		private static void SendChanges()
		{
			sb.Length = 0;
			int count = 0;

			foreach (var car in Cars.All)
			{
				var bs = car != null ? car.brakeSystem : null;
				if (bs == null)
					continue;

				Sample(car!, bs);
				string key = Cars.Key(car!);

				if (lastSent.TryGetValue(key, out var last) && !Changed(last, sample))
					continue;

				if (last == null)
					lastSent[key] = last = new float[COUNT];
				Array.Copy(sample, last, COUNT);

				Append(key, sample);
				if (++count >= PER_PACKET)
				{
					Net.BroadcastBrakeStates(sb.ToString());
					sb.Length = 0;
					count = 0;
				}
			}

			if (count > 0)
				Net.BroadcastBrakeStates(sb.ToString());
		}

		private static readonly HashSet<string> liveKeys = new HashSet<string>();
		private static readonly List<string> deadKeys = new List<string>();

		/// <summary>Gelöschte Wagen vergessen.</summary>
		private static void PruneSent()
		{
			liveKeys.Clear();
			foreach (var car in Cars.All)
				if (car != null)
					liveKeys.Add(Cars.Key(car));

			deadKeys.Clear();
			foreach (var key in lastSent.Keys)
				if (!liveKeys.Contains(key))
					deadKeys.Add(key);

			foreach (var key in deadKeys)
				lastSent.Remove(key);
		}

		/// <summary>Alle Wagen auf einmal, für einen neu beigetretenen Spieler.</summary>
		internal static string[] Snapshot()
		{
			var list = new List<string>();
			sb.Length = 0;
			int count = 0;

			foreach (var car in Cars.All)
			{
				var bs = car != null ? car.brakeSystem : null;
				if (bs == null)
					continue;

				Sample(car!, bs);
				Append(Cars.Key(car!), sample);
				if (++count >= PER_PACKET)
				{
					list.Add(sb.ToString());
					sb.Length = 0;
					count = 0;
				}
			}

			if (count > 0)
				list.Add(sb.ToString());
			sb.Length = 0;
			return list.ToArray();
		}

		private static void Sample(TrainCar car, BrakeSystem bs)
		{
			sample[SET_PIPE] = bs.brakeset != null ? bs.brakeset.pipePressure : bs.brakePipePressure;
			sample[PIPE] = bs.brakePipePressure;
			sample[CYL] = bs.brakeCylinderPressureUnsmoothed;
			sample[AUX] = bs.auxReservoirPressure;
			sample[CTRL] = bs.controlReservoirPressure;
			sample[MAIN] = mainUnsmoothed(bs);
			sample[FORCE] = ForceRatio(car);
			sample[PIPE_FLOW] = bs.pipeMassFlow;
			sample[EXHAUST] = bs.exhaustMassFlow;
			sample[COMP_RATE] = bs.compressorProductionRate;
			sample[COMP_ON] = bs.compressorActivationSignal ? 1f : 0f;
			sample[FRONT_HOSE] = Hose(bs, front: true);
			sample[REAR_HOSE] = Hose(bs, front: false);
			sample[FACTOR] = bs.brakingFactor;
			sample[UNAFFECTED] = bs.unaffectedTargetBrakingFactor;
			sample[TEMP] = bs.heatController != null ? bs.heatController.temperature : 25f;
		}

		private static float Hose(BrakeSystem bs, bool front)
		{
			try
			{
				var h = front ? bs.Front : bs.Rear;
				return h != null ? h.exhaustFlow : 0f;
			}
			catch { return 0f; }
		}

		private static float StockPerKg(TrainCar car)
		{
			var brakes = car.carLivery != null && car.carLivery.parentType != null ? car.carLivery.parentType.brakes : null;
			return brakes != null ? brakes.MaxBrakingForcePerBogie * CarAir.StockForcePerKg : 0f;
		}

		/// <summary>Bremskraft der Drehgestelle im Verhältnis zur Spiel-Bremskraft (Gestänge/Lastabbremsung).</summary>
		private static float ForceRatio(TrainCar car)
		{
			var bogies = car.Bogies;
			if (bogies == null || bogies.Length == 0 || bogies[0] == null)
				return 1f;
			float stock = StockPerKg(car);
			return stock > 0f ? bogies[0].maxBrakingForcePerKg / stock : 1f;
		}

		private static bool Changed(float[] a, float[] b)
		{
			for (int i = 0; i < COUNT; i++)
				if (Math.Abs(a[i] - b[i]) > threshold[i])
					return true;

			// in die Ruhe zurück: auch kleine Reste exakt nachziehen (Strömung, Zischen, Bremsfaktor 0)
			for (int i = PIPE_FLOW; i < COUNT; i++)
				if ((a[i] == 0f) != (b[i] == 0f))
					return true;

			return false;
		}

		private static void Append(string key, float[] v)
		{
			if (sb.Length > 0)
				sb.Append('|');
			sb.Append(key);
			for (int i = 0; i < COUNT; i++)
			{
				sb.Append(';');
				float f = v[i];
				if (f == 0f)
					sb.Append('0');
				else
					sb.Append(f.ToString("0.####", CultureInfo.InvariantCulture));
			}
		}

		// =================================================
		// Client
		// =================================================
		private sealed class State
		{
			public readonly float[] V = new float[COUNT];
			public BrakeSystem? System;
			public TrainCar? Car;
			public float WrittenPerKg = -1f;
			public float MissingSince = -1f;
		}

		private static readonly Dictionary<string, State> states = new Dictionary<string, State>();
		private static readonly Dictionary<BrakeSystem, State> bySystem = new Dictionary<BrakeSystem, State>();
		private static readonly List<string> unresolved = new List<string>();
		private static float nextResolve;

		/// <summary>True, solange der Client Bremswerte vom Host übernimmt (für die Patches).</summary>
		internal static bool Mirroring;

		/// <summary>Bremswerte vom Host (Client).</summary>
		internal static void ApplyRemote(string data)
		{
			if (string.IsNullOrEmpty(data))
				return;

			foreach (var entry in data.Split('|'))
			{
				var parts = entry.Split(';');
				if (parts.Length < COUNT + 1)
					continue;

				string key = parts[0];
				if (!states.TryGetValue(key, out var st))
				{
					st = new State();
					states[key] = st;
					unresolved.Add(key);
					nextResolve = 0f;
				}

				for (int i = 0; i < COUNT; i++)
				{
					if (float.TryParse(parts[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out float f))
						st.V[i] = f;
				}
			}
		}

		private static void ClientTick()
		{
			// Wagen den Schlüsseln zuordnen (neu gespawnt, gelöscht, ersetzt)
			if (Time.unscaledTime >= nextResolve)
			{
				nextResolve = Time.unscaledTime + 0.5f;
				Resolve();
			}

			Mirroring = bySystem.Count > 0;
		}

		private static readonly Dictionary<string, TrainCar> carsByKey = new Dictionary<string, TrainCar>();

		private static void Resolve()
		{
			bool stale = unresolved.Count > 0;
			if (!stale)
			{
				foreach (var st in states.Values)
				{
					if (st.Car == null || st.System == null || st.Car.brakeSystem != st.System)
					{
						stale = true;
						break;
					}
				}
			}

			if (!stale)
				return;

			deadKeys.Clear();
			carsByKey.Clear();
			foreach (var car in Cars.All)
				if (car != null)
					carsByKey[Cars.Key(car)] = car;

			bySystem.Clear();
			unresolved.Clear();

			foreach (var pair in states)
			{
				var st = pair.Value;
				if (carsByKey.TryGetValue(pair.Key, out var car) && car.brakeSystem != null)
				{
					if (st.Car != car)
						st.WrittenPerKg = -1f;
					st.Car = car;
					st.System = car.brakeSystem;
					bySystem[car.brakeSystem] = st;
				}
				else
				{
					st.Car = null;
					st.System = null;
					float now = Time.unscaledTime;
					if (st.MissingSince < 0f)
						st.MissingSince = now;

					// Wagen gibt es hier (nicht mehr): nach 10 s vergessen
					if (now - st.MissingSince > 10f)
						deadKeys.Add(pair.Key);
					else
						unresolved.Add(pair.Key);
					continue;
				}

				st.MissingSince = -1f;
			}

			foreach (var key in deadKeys)
				states.Remove(key);
		}

		private static bool TryGet(BrakeSystem bs, out State st)
		{
			st = null!;
			return Mirroring && bs != null && bySystem.TryGetValue(bs, out st);
		}

		internal static bool Mirrors(BrakeSystem bs) => Mirroring && bs != null && bySystem.ContainsKey(bs);

		/// <summary>Vor dem Tick des Bremssatzes: Werte des Hosts in die Felder des Spiels.</summary>
		internal static void BeforeSetTick(Brakeset set)
		{
			bool first = true;
			foreach (var bs in set.cars)
			{
				if (!TryGet(bs, out var st))
					continue;

				var v = st.V;
				if (first)
				{
					set.pipePressure = v[SET_PIPE];
					first = false;
				}

				bs.brakeCylinderPressureUnsmoothed = v[CYL];
				bs.auxReservoirPressure = v[AUX];
				bs.controlReservoirPressure = v[CTRL];
				bs.controlReservoirPressureReleased = false;   // der Lösezug wirkt beim Host

				ref float mr = ref mainUnsmoothed(bs);
				if (Math.Abs(mr - v[MAIN]) > 0.0001f)
				{
					mr = v[MAIN];
					bs.Fire_MainReservoirPressureChanged();
				}

				bs.compressorProductionRate = v[COMP_RATE];
				bool compOn = v[COMP_ON] > 0.5f;
				if (bs.hasCompressor && bs.compressorActivationSignal != compOn)
					bs.ToggleCompressorActivationSignal();

				WriteForce(st);
			}
		}

		/// <summary>Nach dem Tick: Leitungsdruck (das Spiel entlüftet offene Enden selbst) und Zischen der Schlauchenden.</summary>
		internal static void AfterSetTick(Brakeset set)
		{
			bool first = true;
			foreach (var bs in set.cars)
			{
				if (!TryGet(bs, out var st))
					continue;

				var v = st.V;
				if (first)
				{
					set.pipePressure = v[SET_PIPE];
					first = false;
				}

				try
				{
					if (bs.Front != null) bs.Front.exhaustFlow = v[FRONT_HOSE];
					if (bs.Rear != null) bs.Rear.exhaustFlow = v[REAR_HOSE];
				}
				catch { }
			}
		}

		internal static void BeforeReadouts(BrakeSystem bs)
		{
			if (!TryGet(bs, out var st))
				return;
			bs.pipeMassFlow = st.V[PIPE_FLOW];
			bs.exhaustMassFlow = st.V[EXHAUST];
		}

		internal static void AfterReadouts(BrakeSystem bs)
		{
			if (TryGet(bs, out var st))
				bs.brakePipePressure = st.V[PIPE];
		}

		/// <summary>
		/// Statt der Bremskraft-Rechnung des Spiels: Bremsfaktor und Hitze des Hosts. Damit stimmt die Kraft
		/// (Bremsfaktor × Kraft je kg) exakt – auch beim Festhalten stehender Züge und bei Überhitzung.
		/// </summary>
		internal static bool ApplyForce(BrakeSystem bs)
		{
			if (!TryGet(bs, out var st))
				return false;

			var v = st.V;
			bs.brakingFactor = v[FACTOR];
			bs.unaffectedTargetBrakingFactor = v[UNAFFECTED];

			if (bs.handbrakePosition > 0f && bs.brakeset != null)
				bs.brakeset.anyHandbrakeApplied = true;

			var heat = bs.heatController;
			if (heat != null)
			{
				heat.temperature = v[TEMP];
				heat.UpdateTemperature(0f, 0f);   // nur Überhitzung/Abminderung aus der Temperatur (inkl. Ereignis)
			}

			bs.BrakingFactorChangeUpdate();
			return true;
		}

		private static void WriteForce(State st)
		{
			var car = st.Car;
			if (car == null || car.Bogies == null)
				return;

			float stock = StockPerKg(car);
			if (stock <= 0f)
				return;

			float perKg = stock * (st.V[FORCE] > 0f ? st.V[FORCE] : 1f);
			bool write = Math.Abs(perKg - st.WrittenPerKg) > 1e-9f;
			if (!write)
			{
				// Drehgestell ersetzt oder von außen verändert?
				foreach (var bogie in car.Bogies)
					if (bogie != null && bogie.maxBrakingForcePerKg != perKg) { write = true; break; }
			}

			if (!write)
				return;

			foreach (var bogie in car.Bogies)
				if (bogie != null)
					bogie.maxBrakingForcePerKg = perKg;
			st.WrittenPerKg = perKg;
		}

		/// <summary>Sitzung beendet: Spiel-Bremskraft zurück, alles vergessen.</summary>
		internal static void Clear()
		{
			foreach (var st in states.Values)
			{
				var car = st.Car;
				if (car == null || car.Bogies == null || st.WrittenPerKg < 0f)
					continue;
				float stock = StockPerKg(car);
				if (stock <= 0f)
					continue;
				foreach (var bogie in car.Bogies)
					if (bogie != null)
						bogie.maxBrakingForcePerKg = stock;
			}

			states.Clear();
			bySystem.Clear();
			unresolved.Clear();
			carsByKey.Clear();
			lastSent.Clear();
			Mirroring = false;
		}
	}

	// =================================================
	// Patches (wirken nur beim Client, solange er Werte vom Host hat)
	// =================================================

	[HarmonyPatch(typeof(Brakeset), "Tick")]
	internal static class BrakeSync_SetTick_Patch
	{
		[HarmonyPriority(Priority.First)]
		private static void Prefix(Brakeset __instance)
		{
			if (BrakeSync.Mirroring)
				BrakeSync.BeforeSetTick(__instance);
		}

		[HarmonyPriority(Priority.Last)]
		private static void Postfix(Brakeset __instance)
		{
			if (BrakeSync.Mirroring)
				BrakeSync.AfterSetTick(__instance);
		}
	}

	/// <summary>Die Luft-Methoden des Spiels stehen beim Client still – die Luft kommt vom Host.</summary>
	[HarmonyPatch]
	internal static class BrakeSync_StockAir_Patch
	{
		private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
		{
			foreach (var name in StockAirPatches.Methods)
				yield return AccessTools.DeclaredMethod(typeof(BrakeSystem), name);
		}

		private static bool Prefix(BrakeSystem __instance) => !BrakeSync.Mirrors(__instance);
	}

	[HarmonyPatch(typeof(Brakeset), "BalanceMainReservoirs")]
	internal static class BrakeSync_Balance_Patch
	{
		private static bool Prefix(Brakeset __instance) =>
			!BrakeSync.Mirroring || __instance.cars.Count == 0 || !BrakeSync.Mirrors(__instance.firstCar);
	}

	[HarmonyPatch(typeof(BrakeSystem), "UpdateReadouts")]
	internal static class BrakeSync_Readouts_Patch
	{
		private static void Prefix(BrakeSystem __instance)
		{
			if (BrakeSync.Mirroring)
				BrakeSync.BeforeReadouts(__instance);
		}

		private static void Postfix(BrakeSystem __instance)
		{
			if (BrakeSync.Mirroring)
				BrakeSync.AfterReadouts(__instance);
		}
	}

	[HarmonyPatch(typeof(BrakeSystem), "SimulateBrakingForce")]
	internal static class BrakeSync_Force_Patch
	{
		private static bool Prefix(BrakeSystem __instance) =>
			!BrakeSync.Mirroring || !BrakeSync.ApplyForce(__instance);
	}
}
