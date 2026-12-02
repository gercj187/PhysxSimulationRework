#nullable disable
using System;
using DV.Simulation.Brake;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using PhysxSimulationRework.BrakeModel.Sim;

namespace PhysxSimulationRework.BrakeModel.Patches
{
    /// <summary>Adds the model's own air to each car's save entry (<see cref="SavedAir"/>).</summary>
    [HarmonyPatch(typeof(CarsSaveManager), nameof(CarsSaveManager.GetCarSaveData))]
    internal static class CarSavePatch
    {
        private static void Postfix(TrainCar car, JObject __result)
        {
            try
            {
                var entry = SavedAir.Write(car != null ? car.brakeSystem : null);
                if (entry != null && __result != null)
                    __result[SavedAir.Key] = entry;
            }
            catch (Exception e)
            {
                Main.Mod?.Logger.Warning($"Failed to save brake state for {(car != null ? car.ID : "a car")}: {e}");
            }
        }
    }

    /// <summary>Holds a saved car's own air until the model builds the car's (<see cref="SavedAir"/>).</summary>
    [HarmonyPatch(typeof(CarsSaveManager), "InstantiateCarFromSavegame")]
    internal static class CarLoadPatch
    {
        private static void Postfix(JObject carData, TrainCar __result)
        {
            try
            {
                if (__result != null && carData != null && carData[SavedAir.Key] is JObject entry)
                    SavedAir.Hold(__result.brakeSystem, entry);
            }
            catch (Exception e)
            {
                Main.Mod?.Logger.Warning($"Failed to load brake state for {(__result != null ? __result.ID : "a car")}: {e}");
            }
        }
    }
}
