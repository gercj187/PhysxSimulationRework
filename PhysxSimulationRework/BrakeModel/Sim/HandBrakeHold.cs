#nullable disable
using System.Collections.Generic;
using System.Linq;
using DV.Simulation.Brake;
using DV.Utils;
using HarmonyLib;
using PhysxSimulationRework.BrakeModel.Core;
using UnityEngine;
using UnityModManagerNet;

namespace PhysxSimulationRework.BrakeModel.Sim
{
 internal sealed class HandBrakeHold : MonoBehaviour
    {
        // A cut every car of which is slower than this, m/s, stands (the freeze acts under 0.01–0.1).
        private const float StandingSpeed = 0.15f;

        // The braking factors either side of the game's freeze at a half.
        private const float Frozen = 0.55f;
        private const float Free = 0.45f;

        // A car whose brakes give less than this target factor is unbraked here.
        private const float Braked = 0.01f;

        private readonly Dictionary<TrainCar, float> fresh = new Dictionary<TrainCar, float>();
        private readonly List<TrainCar> due = new List<TrainCar>();
        // Each cut with a fresh car, and when its newest fresh car appeared.
        private readonly Dictionary<Trainset, float> newest = new Dictionary<Trainset, float>();
        private readonly List<HeldCar> held = new List<HeldCar>();
        private readonly struct ScaledCar
        {
            public readonly TrainCar Car;
            public readonly CarAir Air;

            public ScaledCar(TrainCar car, CarAir air)
            {
                Car = car;
                Air = air;
            }
        }

        // The cars currently held: each held car's CarAir.HoldStamp equals holdStamp for this frame, and 0 once removed.
        private readonly List<ScaledCar> scaled = new List<ScaledCar>();
        private int holdStamp;

        // Each standing cut's last weighing (Holding.Weighed). A coupling or uncoupling makes new cuts, weighed afresh.
        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Trainset, Holding.Weighed> weighings =
            new System.Runtime.CompilerServices.ConditionalWeakTable<Trainset, Holding.Weighed>();
        private double nextOffset;

        // The slowest the game's freeze lets go of a car, m/s, on the level (StopCreep): a cut none of whose cars is faster
        // isn't creeping.
        private const float SlowestCreep = 0.01f;

        // The cars whose hand brakes SecureFresh set, until they come off or a driver takes them over.
        private readonly HashSet<TrainCar> secured = new HashSet<TrainCar>();
        private readonly List<TrainCar> freed = new List<TrainCar>();
        private readonly Dictionary<Trainset, bool> drivenSets = new Dictionary<Trainset, bool>();
        private float nextFreeing;

        // How often the cuts secured here are looked at for a driver, s.
        private const float FreeingInterval = 0.5f;
        private CarSpawner spawner;

        // The game's easing rate for a car's braking factor (BrakeSystem.brakingFactorRef, internal).
        private static readonly AccessTools.FieldRef<BrakeSystem, float> easingRate = AccessTools.FieldRefAccess<BrakeSystem, float>("brakingFactorRef");

        private void LateUpdate()
        {
            Watch();
            if (++holdStamp == 0)
                holdStamp = 1;
            if (Main.Active)
            {
                SecureFresh();
                FreeForDrivers();
                foreach (var set in Trainset.allSets)
                    if (set != null && (Standing(set, out var fastest) || Settling(set, out fastest)))
                        Hold(set, fastest);
            }
            // A car no longer held gets back its force per kg and its factor at once: the rigging's or the game's (a review,
            // 2026-10-27: with the brake force from the load, the rigging stops rewriting it, and the scaled force stayed).
            var kept = 0;
            for (var i = 0; i < scaled.Count; i++)
            {
                var entry = scaled[i];
                if (entry.Air.HoldStamp == holdStamp)
                {
                    if (kept != i)
                        scaled[kept] = entry;
                    kept++;
                    continue;
                }
                entry.Air.HoldStamp = 0;
                var car = entry.Car;
                if (car != null && !(car.brakeSystem != null && BrakeSets.TryGet(car.brakeSystem, out var current) && current.HoldStamp == holdStamp))
                    Restore(car);
            }
            if (kept < scaled.Count)
                scaled.RemoveRange(kept, scaled.Count - kept);
        }

        // Follows the game's spawner, which isn't there until a game loads (it isn't made on demand: no AllowAutoCreate).
        private void Watch()
        {
            var current = SingletonBehaviour<CarSpawner>.Instance;
            if (current == spawner)
                return;
            if (spawner != null)
                spawner.CarSpawned -= OnSpawned;
            spawner = current;
            fresh.Clear();
            secured.Clear();
            if (spawner != null)
                spawner.CarSpawned += OnSpawned;
        }

        // Only while the model runs: kept, every cut spawned with it off was weighed in one frame when it came on, and any
        // its brakes couldn't hold had its hand brakes set, however long it had stood.
        private void OnSpawned(TrainCar car)
        {
            if (car != null && Main.Active)
                fresh[car] = Time.time;
        }

        private static bool Standing(Trainset set) => Standing(set, out _);

        // Whether every car of the cut stands, and then the most any of them moves, m/s, in any direction. A car's speed
        // in any direction is at least its speed along the track, so one under the limit that way stands without the
        // dearer reading along the track.
        private static bool Standing(Trainset set, out float fastest)
        {
            var most = 0f;
            foreach (var car in set.cars)
            {
                if (car == null || car.derailed)
                {
                    fastest = 0f;
                    return false;
                }
                var speed = car.rb != null ? car.rb.velocity.sqrMagnitude : 0f;
                if (speed > StandingSpeed * StandingSpeed && Mathf.Abs(car.GetForwardSpeed()) > StandingSpeed)
                {
                    fastest = 0f;
                    return false;
                }
                most = Mathf.Max(most, speed);
            }
            fastest = Mathf.Sqrt(most);
            return true;
        }

        // Whether a cut that isn't standing is a fresh one still settling from the game's jolt as it appears, to be held
        // all the same (FreshCut.Settling), and the most any of its cars moves, m/s.
        private bool Settling(Trainset set, out float fastest)
        {
            fastest = 0f;
            if (!Fresh(set))
                return false;
            var most = 0f;
            foreach (var car in set.cars)
            {
                if (car == null || car.derailed || car.IsLoco)
                    return false;
                if (car.rb != null)
                    most = Mathf.Max(most, car.rb.velocity.sqrMagnitude);
            }
            fastest = Mathf.Sqrt(most);
            return FreshCut.Settling(fastest, hasEngine: false, driven: BrakeSets.AiDriven(set));
        }

        // Sets the freeze for a standing cut from whether its brakes hold it. A cut just spawned or loaded is frozen outright,
        // its unbraked cars too, until it's weighed and secured (SecureFresh), so it can't roll off before then (a review,
        // 2026-10-27: a fresh cut with no brake on had nothing to freeze).
        private void Hold(Trainset set, float fastest)
        {
            var unweighed = Fresh(set);
            var holdsKnown = unweighed;
            var holds = unweighed;
            var frozen = false;
            foreach (var car in set.cars)
            {
                var brakes = car.brakeSystem;
                // The cars the model ran this frame (the hold runs only while the model does).
                if (brakes == null || !BrakeSets.TryGet(brakes, out var air) || !air.Handled)
                    continue;
                var target = brakes.unaffectedTargetBrakingFactor * brakes.heatController.overheatReductionFactor;
                if (target < Braked && !unweighed)
                    continue;
                if (!holdsKnown)
                {
                    holds = Holds(set);
                    holdsKnown = true;
                }
                var factor = holds ? Mathf.Max(target, Frozen) : Mathf.Min(target, Free);
                // The same force at the new factor; none for an unbraked car frozen. Not where another mod keeps the force.
                if (!ForceKeptByOtherMod(car))
                {
                    var basePerKg = air.Rigging != null ? air.RiggedPerKg : StockPerKg(car);
                    foreach (var bogie in car.Bogies)
                        if (bogie != null)
                            bogie.maxBrakingForcePerKg = basePerKg * Mathf.Max(0f, target) / factor;
                    air.MarkRiggingDirty();
                }
                SetFactor(brakes, factor);
                if (air.HoldStamp == 0)
                    scaled.Add(new ScaledCar(car, air));
                air.HoldStamp = holdStamp;
                frozen |= holds;
            }
            if (!holdsKnown)
                weighings.Remove(set);
            if (frozen && !Net.IsGuest && fastest > SlowestCreep)
                StopCreep(set);
        }

        // Whether the cut's brakes hold it, from its last weighing while that stands (Holding.Weighed): weighed again when
        // a car's braking or mass has changed, and twice a second regardless. Logs once when a standing cut transitions
        // from holding (or newly weighed) to not holding, so rolling cuts leave a concise diagnostic record.
        private bool Holds(Trainset set)
        {
            if (!weighings.TryGetValue(set, out var weighed))
            {
                // Each new cut's refresh a little apart from the last one's.
                nextOffset = (nextOffset + 0.07) % Holding.Weighed.RefreshSeconds;
                weighed = new Holding.Weighed(nextOffset);
                weighings.Add(set, weighed);
            }
            var inputs = Inputs(set);
            if (weighed.Due(inputs, Time.time))
            {
                var weight = Weigh(set);
                if (weighed.Record(inputs, Time.time, weight, loggable: !HasEngineOrPlayer(set)))
                    Main.Mod?.Logger.Log(string.Format(
                        System.Globalization.CultureInfo.InvariantCulture,
                        "Standing cut {0} ({1} {2}, {3:F0} t on {4:F2}% grade) cannot hold: {5:F1} kN holding vs {6:F1} kN gravity pull",
                        set.firstCar?.ID ?? "?",
                        set.cars.Count,
                        set.cars.Count == 1 ? "car" : "cars",
                        weight.Mass / 1000.0,
                        weight.GradePercent,
                        weight.HoldingForce / 1000.0,
                        weight.Pull / 1000.0));
            }
            return weighed.Holds;
        }

        // Driven or locomotive sets (and any set the player is riding) are skipped for the standing-cut roll log so normal
        // hill starts don't spam the log.
        private static bool HasEngineOrPlayer(Trainset set)
        {
            var playerCar = PlayerManager.Car;
            foreach (var car in set.cars)
                if (car != null && (car.IsLoco || car == playerCar))
                    return true;
            return false;
        }

        // What a weighing changes with from frame to frame, summed up: each car's braking, to a thousandth of full, and
        // its mass, to the kilogram.
        private static int Inputs(Trainset set)
        {
            var cars = set.cars;
            var sum = cars.Count;
            unchecked
            {
                for (var i = 0; i < cars.Count; i++)
                {
                    var car = cars[i];
                    var brakes = car.brakeSystem;
                    var target = brakes != null ? brakes.unaffectedTargetBrakingFactor * brakes.heatController.overheatReductionFactor : 0f;
                    var mass = car.massController != null ? car.massController.TotalMass : 0f;
                    sum = sum * 31 + Mathf.RoundToInt(target * 1000f);
                    sum = sum * 31 + Mathf.RoundToInt(mass);
                }
            }
            return sum;
        }

        // The game freezes a slow car only under a hair of speed, 0.01 m/s on the level to 0.1 at 5°, and below 0.1 m/s fades
        // its brake force with its speed (Bogie.FixedUpdate). A cut its brakes hold, once something set it moving past the
        // freeze, came back to rest only if its brakes were several times gravity's pull (about 5 times on 1 %): one that
        // only just held crept on for good, at the speed where its faded force met the pull, about 0.1 m/s (Torun,
        // 2026-10-31, after a cut slid: "the slightest amount of motion which then adds up over time"; and "some sort of
        // small impulse ... as a result of client-host interaction" to set it going). Its brakes hold it, as a real car's
        // do at a standstill, so it's stopped and the game's freeze takes it. The host's, which owns movement. Only a cut
        // without an engine: a train starting before its rear has released is pulled by its engine, not creeping.
        private static void StopCreep(Trainset set)
        {
            var creeping = false;
            foreach (var car in set.cars)
            {
                if (car == null)
                    continue;
                if (car.IsLoco)
                    return;
                var x = Mathf.Abs(car.transform.localEulerAngles.x);
                var degrees = x > 180f ? Mathf.Abs(x - 360f) : x;
                // On 5° and steeper the game doesn't freeze, and neither does this.
                if (degrees >= 5f)
                    return;
                creeping |= Mathf.Abs(car.GetForwardSpeed()) > Mathf.Lerp(0.01f, 0.1f, Mathf.InverseLerp(0f, 5f, degrees));
            }
            if (!creeping)
                return;
            foreach (var car in set.cars)
            {
                if (car == null)
                    continue;
                Stop(car.rb);
                foreach (var bogie in car.Bogies)
                    if (bogie != null)
                        Stop(bogie.rb);
            }
        }

        private static void Stop(Rigidbody body)
        {
            if (body == null || body.isKinematic)
                return;
            body.velocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
        }

        // The Wardale 5AT's Kss brake plugin, when it runs: it keeps the 5AT's force per kg (Holding.ForceKeptByOtherMod).
        private static UnityModManager.ModEntry wardaleBrakes;
        private static bool lookedForWardaleBrakes;

        private static bool ForceKeptByOtherMod(TrainCar car)
        {
            if (!lookedForWardaleBrakes)
            {
                wardaleBrakes = UnityModManager.FindMod(Holding.WardaleBrakesId);
                lookedForWardaleBrakes = true;
            }
            var type = car.carLivery != null ? car.carLivery.parentType : null;
            return Holding.ForceKeptByOtherMod(type != null ? type.id : null, wardaleBrakes != null && wardaleBrakes.Active);
        }

        private static void SetFactor(BrakeSystem brakes, float factor)
        {
            brakes.brakingFactor = factor;
            easingRate(brakes) = 0f;
        }

        private bool Fresh(Trainset set)
        {
            if (fresh.Count == 0 || Net.IsGuest)
                return false;
            foreach (var car in set.cars)
                if (car != null && fresh.ContainsKey(car))
                    return true;
            return false;
        }

        // Weighs the cut's brakes against gravity along its grade: each car's force as the game will give it.
        private Holding.CutWeight Weigh(Trainset set)
        {
            held.Clear();
            var cars = set.cars;
            for (var i = 0; i < cars.Count; i++)
            {
                var car = cars[i];
                if (car == null)
                    continue;
                var brakes = car.brakeSystem;
                var mass = car.massController != null ? car.massController.TotalMass : 0f;
                var force = 0f;
                if (brakes != null)
                {
                    var target = brakes.unaffectedTargetBrakingFactor * brakes.heatController.overheatReductionFactor;
                    var perKg = BasePerKg(car);
                    foreach (var bogie in car.Bogies)
                        if (bogie != null && bogie.rb != null)
                            force += target * perKg * bogie.rb.mass;
                }
                var forward = car.transform.forward;
                var sense = Sense(cars, i);
                var rolling = car.carLivery != null && car.carLivery.parentType != null ? car.carLivery.parentType.RollingResistanceCoef : 0.002f;
                held.Add(new HeldCar(mass, force, forward.y * sense, rolling));
            }
            return Holding.Weigh(held);
        }

        // Whether car i faces along the cut, from its first car to its last, by its couplings rather than its heading (a review,
        // 2026-10-27: around a hairpin, a car's heading against the first car's turns it back). +1 along, -1 against.
        private static float Sense(List<TrainCar> cars, int i)
        {
            var car = cars[i];
            if (cars.Count < 2)
                return 1f;
            if (i == 0)
                return Joins(car.rearCoupler, cars[1]) ? -1f : 1f;
            if (Joins(car.frontCoupler, cars[i - 1]))
                return -1f;
            if (Joins(car.rearCoupler, cars[i - 1]))
                return 1f;
            // Not in coupling order: by heading against the car before it, as that one faces.
            return Vector3.Dot(car.transform.forward, cars[i - 1].transform.forward) < 0f ? -Sense(cars, i - 1) : Sense(cars, i - 1);
        }

        private static bool Joins(Coupler coupler, TrainCar other) =>
            coupler != null && coupler.coupledTo != null && coupler.coupledTo.train == other;

        // The car's force per kg before the freeze's scaling: the rigging's as set this frame, or the game's own.
        private static float BasePerKg(TrainCar car)
        {
            if (BrakeSets.TryGet(car.brakeSystem, out var air) && air.Rigging != null)
                return air.RiggedPerKg;
            return StockPerKg(car);
        }

        private static float StockPerKg(TrainCar car) =>
            car.carLivery != null && car.carLivery.parentType != null
                ? car.carLivery.parentType.brakes.MaxBrakingForcePerBogie * CarAir.StockForcePerKg
                : 0f;

        private static void Restore(TrainCar car)
        {
            // With the model off, the game's force: the rigging's isn't kept up then.
            var brakes = car.brakeSystem;
            CarAir air = null;
            var hasAir = brakes != null && BrakeSets.TryGet(brakes, out air);
            var perKg = Main.Active && hasAir && air.Rigging != null ? air.RiggedPerKg : StockPerKg(car);
            if (!ForceKeptByOtherMod(car))
            {
                foreach (var bogie in car.Bogies)
                    if (bogie != null)
                        bogie.maxBrakingForcePerKg = perKg;
                if (hasAir)
                    air.MarkRiggingDirty();
            }
            if (brakes != null)
                SetFactor(brakes, brakes.unaffectedTargetBrakingFactor * brakes.heatController.overheatReductionFactor);
        }

        // A cut the game spawned or loaded, weighed once its couplings have formed and it stands (FreshCut.Next): if its
        // brakes can't hold it, its hand brakes go on. Until then it stays fresh, frozen whenever it stands (Hold).
        private void SecureFresh()
        {
            if (fresh.Count == 0 || Net.IsGuest)
                return;
            due.Clear();
            newest.Clear();
            foreach (var pair in fresh)
            {
                var set = pair.Key != null ? pair.Key.trainset : null;
                if (set == null)
                {
                    due.Add(pair.Key);
                    continue;
                }
                if (!newest.TryGetValue(set, out var at) || pair.Value > at)
                    newest[set] = pair.Value;
            }
            foreach (var car in due)
                fresh.Remove(car);
            foreach (var entry in newest)
            {
                var set = entry.Key;
                var age = Time.time - entry.Value;
                if (age < FreshCut.WeighAfter)
                    continue;
                var standing = Standing(set);
                var driven = BrakeSets.AiDriven(set);
                var step = FreshCut.Next(age, standing, driven);
                if (step == FreshCut.Step.Wait)
                    continue;
                foreach (var car in set.cars)
                    fresh.Remove(car);
                if (step == FreshCut.Step.Drop)
                {
                    if (!driven)
                        Main.Mod?.Logger.Log($"A new cut of {set.cars.Count} cars was still moving {FreshCut.GiveUpAfter:F0} s after it appeared, so it's left as it is (from {set.firstCar?.ID})");
                    continue;
                }
                // Weighed last: it works out every car's force.
                if (!FreshCut.Secures(standing, driven, Weigh(set).Holds))
                    continue;
                var set_ = 0;
                foreach (var car in set.cars)
                    if (car.brakeSystem != null && car.brakeSystem.hasHandbrake && car.brakeSystem.handbrakePosition < 1f)
                    {
                        car.brakeSystem.SetHandbrakePosition(1f);
                        secured.Add(car);
                        set_++;
                    }
                if (set_ > 0)
                    Main.Mod?.Logger.Log($"Set {set_} hand brakes on a standing cut of {set.cars.Count} cars that its brakes couldn't hold (from {set.firstCar?.ID})");
            }
        }

        // Hand brakes SecureFresh set come off when a driver takes their cut over (AI Traffic puts its driver on a few frames
        // after spawning, and may not have by the time the cut is weighed); one anyone has moved since is no longer this mod's.
        private void FreeForDrivers()
        {
            if (secured.Count == 0 || Net.IsGuest || Time.time < nextFreeing)
                return;
            nextFreeing = Time.time + FreeingInterval;
            // Without AI Traffic no driver will come.
            if (!BrakeSets.AiTrafficPresent)
            {
                secured.Clear();
                return;
            }
            freed.Clear();
            drivenSets.Clear();
            foreach (var car in secured)
            {
                if (car == null || car.brakeSystem == null || car.brakeSystem.handbrakePosition < FreshCut.FullOn)
                {
                    freed.Add(car);
                    continue;
                }
                var set = car.trainset;
                if (set == null)
                    continue;
                if (!drivenSets.TryGetValue(set, out var driven))
                    drivenSets[set] = driven = BrakeSets.AiDriven(set);
                if (FreshCut.Frees(driven, car.brakeSystem.handbrakePosition))
                {
                    car.brakeSystem.SetHandbrakePosition(0f);
                    freed.Add(car);
                    Main.Mod?.Logger.Log($"Took off the hand brake set on {car.ID}: a driver has taken its train (AI Traffic)");
                }
            }
            foreach (var car in freed)
                secured.Remove(car);
        }
    }
}
