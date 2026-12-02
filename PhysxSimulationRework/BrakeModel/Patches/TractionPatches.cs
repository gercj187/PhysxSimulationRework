#nullable disable
using HarmonyLib;
using LocoSim.Implementations;
using PhysxSimulationRework.BrakeModel.Sim;

namespace PhysxSimulationRework.BrakeModel.Patches
{
    /// <summary>
    /// Holds a throttle the brakes have cut at idle (<see cref="TractionCuts"/>):
    /// whatever feeds it from outside is kept as what the driver asks, and the
    /// port takes 0. Only the ports of engines cut now are touched.
    /// </summary>
    [HarmonyPatch(typeof(Port), nameof(Port.ExternalValueUpdate))]
    [OptionalPatch]
    internal static class TractionThrottlePatch
    {
        // PSR: Schutz gegen Endlos-Schleifen. Manche Custom-Loks (CCL, z. B. HX895) koppeln Hebel und Port in
        // beide Richtungen: Hält die Sperre den Port auf 0, stellt der Hebel ihn zurück, das ruft diesen Patch
        // erneut auf … bis zum Stapelüberlauf (Absturz ohne Log). Verschachtelt wird darum nicht mehr eingegriffen.
        [System.ThreadStatic] private static int depth;
        private static bool warned;

        private static void Prefix(Port __instance, ref float newValue)
        {
            depth++;
            if (depth > 2)
            {
                if (!warned)
                {
                    warned = true;
                    PhysxSimulationRework.ModLog.Warn($"Traction cut: throttle port '{__instance?.id}' feeds itself back - not held while that happens");
                }
                return;
            }
            TractionCuts.Feed(__instance, ref newValue);
        }

        private static void Finalizer() => depth--;
    }
}
