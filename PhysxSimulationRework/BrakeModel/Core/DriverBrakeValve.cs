#nullable disable
using System;

namespace PhysxSimulationRework.BrakeModel.Core
{
    /// <summary>Where the driver's brake valve handle stands.</summary>
    public enum DriverValvePosition
    {
        /// <summary>A filling stroke: main reservoir air straight into the pipe, leaving it overcharged, to release a long train quickly.</summary>
        Fill,

        /// <summary>Running: the pipe held at its charged pressure, any overcharge let down slowly.</summary>
        Running,

        /// <summary>Service: the pipe held under running by <see cref="DriverBrakeValve.ServiceReduction"/>.</summary>
        Service,

        /// <summary>Lap, on a manual-lap valve: the equalizing reservoir held where it stands, and the pipe with it.</summary>
        Lap,

        /// <summary>
        /// Service on a manual-lap valve: the equalizing reservoir let down
        /// through the service exhaust for as long as the handle stays, the
        /// driver lapping it at the reduction wanted.
        /// </summary>
        Apply,

        /// <summary>Emergency: the pipe opened wide to the air.</summary>
        Emergency,

        /// <summary>
        /// Lap without feed, the No. 394's III: the pipe cut off from the main
        /// reservoir and from the air, so it holds where it stands and leaks
        /// creep it down (KirVeliky's tables: "Completely isolates BP from MR").
        /// <see cref="Lap"/> is its IV, lap with feed.
        /// </summary>
        LapWithoutFeed,

        /// <summary>
        /// Slow service, the No. 394's VA: the equalizing reservoir let down
        /// slowly, "used to gently gather slack on long freight trains"
        /// (KirVeliky's tables), for as long as the handle stays.
        /// </summary>
        SlowApply,

        /// <summary>
        /// Holding, on the H-6: the pipe fed as in running, while the engine's
        /// own automatic brake is held applied as the train releases and
        /// recharges (Wood, The Westinghouse E-T Air Brake Instruction Pocket
        /// Book, p. 140; ICS, The Westinghouse Air-Brake Handbook, 1918,
        /// p. 140).
        /// </summary>
        Holding,
    }

    /// <summary>
    /// The sizes and settings of a self-lapping driver's brake valve, after
    /// the UIC valve Pugi et al. (2004) model. Bores not given by a source
    /// are inferred and checked by the tests.
    /// </summary>
    public sealed class DriverBrakeValveSpec
    {
        /// <summary>The equalizing reservoir, m³: the valve's reference for the pipe (inferred).</summary>
        public double EqualizingVolume { get; set; } = 0.005;

        /// <summary>The pipe's running pressure, gauge Pa: 5 bar (UIC 540).</summary>
        public double Running { get; set; } = 5.0 * Air.Bar;

        /// <summary>The deepest service reduction, Pa: 1.5 bar to full service.</summary>
        public double FullService { get; set; } = 1.5 * Air.Bar;

        /// <summary>
        /// The least service reduction a self-lapping handle makes, Pa: none
        /// on the European valve. The American 26-L's first notch is a
        /// minimum reduction of about 6–8 psi, as an AB train needs one that
        /// deep to apply and stay applied.
        /// </summary>
        public double MinimumReduction { get; set; }

        /// <summary>
        /// The low-pressure overcharge a filling stroke leaves, Pa (inferred;
        /// Pugi et al.'s rapid charging position overfeeds the pipe to 6.5
        /// bar absolute while held).
        /// </summary>
        public double Overcharge { get; set; } = 0.4 * Air.Bar;

        /// <summary>
        /// How far over running a filling stroke can drive the pipe at the
        /// engine, Pa (inferred). Held too long, it still overcharges the
        /// front cars' control reservoirs, and they drag when it drops.
        /// </summary>
        public double FillLimit { get; set; } = 1.0 * Air.Bar;

        /// <summary>
        /// How fast the overcharge is let down in running, Pa/s (inferred:
        /// 0.4 bar in 4 minutes, well under the 0.3 bar a minute the cars'
        /// valves ignore).
        /// </summary>
        public double OverchargeLetDown { get; set; } = 0.4 * Air.Bar / 240;

 public double StrokeLetDown { get; set; } = 0.35 * Air.Bar;

        /// <summary>
        /// How close the pipe at the engine must come to the valve's
        /// reference after a release from an application before the
        /// overcharge's let-down resumes, Pa (provisional, with
        /// <see cref="ReleaseHoldLimit"/>): within the cars' 0.05 bar release
        /// margin, so the cars whose control reservoirs hold the overcharge
        /// see the pipe come back to it and release fully.
        /// </summary>
        public double ReleaseHoldBand { get; set; } = 0.01 * Air.Bar;

        /// <summary>
        /// The longest the let-down waits for a release, s (provisional): a
        /// pipe that never comes back to the reference, as a leaking one,
        /// lets the overcharge down from then on.
        /// </summary>
        public double ReleaseHoldLimit { get; set; } = 600;

        /// <summary>
        /// Angleichen (equalizing): while its button is held in running, how
        /// fast the valve raises the overcharge, Pa/s; 0 for a valve without
        /// it (American). Provisional: cj187 (2026-11-14) gives only "press
        /// and hold a button to slowly fill till 5.4-5.5 bar"; 0.02 bar/s
        /// takes 20 s to 5.4 and 25 s to 5.5, slow enough to stop where you
        /// want. Let go, it comes down at <see cref="OverchargeLetDown"/>, his
        /// "each 0.1 bar takes about one minute".
        /// </summary>
        public double AdjustRate { get; set; } = 0.02 * Air.Bar;

        /// <summary>The most Angleichen raises the pipe over running, Pa: his "5.4-5.5 bar".</summary>
        public double AdjustLimit { get; set; } = 0.5 * Air.Bar;

 public bool LetsDownRelease { get; set; }

 public bool FillingStroke { get; set; } = true;

        /// <summary>
        /// Whether the relay feeds the pipe in lap and in a manual-lap service,
        /// holding it to the equalizing reservoir against leaks, as self-lapping
        /// valves do. The H-6 doesn't: lapped, "pressure is no longer being
        /// supplied to the brake pipe and there is no further reduction of the
        /// latter except from leakage" (Wood p. 143), and in service its
        /// discharge valve only exhausts (p. 154).
        /// </summary>
        public bool MaintainsInLap { get; set; } = true;

        /// <summary>
        /// The H-6's warning port: in release the feed valve's air blows
        /// through it to the air, "giving warning of the possibility of brake
        /// pipe overcharge" (Wood p. 161). Closed on the other valves. Its
        /// bore is inferred, for a blow about a quarter as loud as the game's
        /// loudest exhaust.
        /// </summary>
        public Orifice WarningPort { get; set; } = new Orifice(0);

        /// <summary>The equalizing reservoir's charging port from the main reservoir.</summary>
        public Orifice EqualizingCharge { get; set; } = new Orifice(1.2);

 public bool EqualizingFollowsPipe { get; set; }

 public Orifice EqualizingPort { get; set; } = new Orifice(6.0);

        /// <summary>The equalizing reservoir's service exhaust, which sets the service rate (inferred: 1.5 bar in about 5 s).</summary>
        public Orifice EqualizingExhaust { get; set; } = new Orifice(1.4);

        /// <summary>The relay valve's supply from the main reservoir to the pipe, wide open.</summary>
        public Orifice RelaySupply { get; set; } = new Orifice(8.0);

        /// <summary>The relay valve's exhaust from the pipe, wide open: about 15 % of the emergency port's area (Melzi and Grasso 2018).</summary>
        public Orifice RelayExhaust { get; set; } = new Orifice(9.7);

        /// <summary>The emergency port (inferred: a 25 mm bore).</summary>
        public Orifice EmergencyPort { get; set; } = new Orifice(25.0);

        /// <summary>The filling stroke's port from the main reservoir to the pipe.</summary>
        public Orifice FillPort { get; set; } = new Orifice(12.0);

        /// <summary>The pipe-to-reservoir difference, Pa, over which the relay opens from shut to wide (inferred).</summary>
        public double RelayBand { get; set; } = 0.1 * Air.Bar;

        /// <summary>The difference, Pa, the relay ignores (inferred).</summary>
        public double RelayDeadBand { get; set; } = 0.0005 * Air.Bar;   // PSR: 0,005 → 0,0005 bar, sonst blieb die Leitung bei 4,99 bar stehen

        /// <summary>A European valve: a filling stroke leaves a low-pressure overcharge, let down slowly.</summary>
        public static DriverBrakeValveSpec Uic() => new DriverBrakeValveSpec();

        /// <summary>
        /// An American valve (the 26-L self-lapping, or the H-6 of the 6-ET's
        /// Release, Running, Lap, Service, and Emergency): release feeds main
        /// reservoir air straight in, and running lets what it put in bleed
        /// away slowly, so the cars' reservoirs follow it down without
        /// applying. The 26-L has no filling stroke. Its first service notch
        /// is a 0.45 bar minimum reduction: lighter, the pipe's rebound along
        /// a long train released most of its cars (a second review,
        /// 2026-10-24).
        /// </summary>
        public static DriverBrakeValveSpec American() => new DriverBrakeValveSpec
        {
            Overcharge = 0,
            StrokeLetDown = 0,
            AdjustRate = 0,
            MinimumReduction = 0.45 * Air.Bar,
            LetsDownRelease = true,
            FillingStroke = false,
        };

        /// <summary>
        /// The H-6 automatic brake valve of the E-T equipment, on an American
        /// steam engine: release, running, holding, lap, service, and emergency.
        /// Its equalizing reservoir is 812 cu in, 13.3 L (ICS p. 370), and falls
        /// in service "at the rate of about 5 pounds for each 2 seconds" (Wood
        /// p. 154), about 0.17 bar/s, so a 1.5 bar reduction takes 8 to 9 s
        /// (the ports set by the tests). Lapped or in service it doesn't feed
        /// the pipe.
        /// </summary>
        public static DriverBrakeValveSpec H6()
        {
            var spec = American();
            spec.EqualizingVolume = 0.0133;
            spec.EqualizingExhaust = new Orifice(H6ServiceBore);
            spec.EqualizingCharge = new Orifice(2.0);
            spec.MaintainsInLap = false;
            spec.WarningPort = new Orifice(WarningBore);
            spec.EqualizingFollowsPipe = true;
            return spec;
        }

        /// <summary>
        /// The No. 394's slow service exhaust from the equalizing reservoir, in VA; closed on the other valves.
        /// </summary>
        public Orifice SlowExhaust { get; set; } = new Orifice(0);

        /// <summary>Whether this is the No. 394, whose handle has the seven positions I to VI with VA (<see cref="Matrosov394At"/>).</summary>
        public bool Matrosov394 { get; set; }

        /// <summary>
        /// The No. 394's position for its handle's stock travel at <paramref name="handle"/>, 0 to 1: II, III, IV, VA, V,
        /// and VI at even steps (0, 0.2, 0.4, 0.6, 0.8, 1), each to halfway to its neighbors. I lies before the travel.
        /// </summary>
        public static DriverValvePosition Matrosov394At(double handle) =>
            handle < 0.1 ? DriverValvePosition.Running
            : handle < 0.3 ? DriverValvePosition.LapWithoutFeed
            : handle < 0.5 ? DriverValvePosition.Lap
            : handle < 0.7 ? DriverValvePosition.SlowApply
            : handle < 0.9 ? DriverValvePosition.Apply
            : DriverValvePosition.Emergency;

        /// <summary>The No. 394's handle positions over its stock travel: II to VI with VA.</summary>
        public const int Matrosov394TravelNotches = 6;

 public static DriverBrakeValveSpec Russian394(double charging = 5.0 * Air.Bar) => new DriverBrakeValveSpec
        {
            EqualizingVolume = 0.020,
            Running = Math.Max(Russian394LowestCharging, Math.Min(Russian394HighestCharging, charging)),
            Overcharge = 0,
            StrokeLetDown = 0,
            AdjustRate = 0,
            // I has no limiter: held, the pipe rises toward the main reservoir.
            FillLimit = 4.0 * Air.Bar,
            OverchargeLetDown = 0.2 * Air.Bar / 100,
            LetsDownRelease = true,
            FillingStroke = true,
            MaintainsInLap = true,
            EqualizingCharge = new Orifice(Russian394ChargeBore),
            EqualizingExhaust = new Orifice(Russian394ServiceBore),
            SlowExhaust = new Orifice(Russian394SlowBore),
            Matrosov394 = true,
        };

        /// <summary>The No. 394's lowest and highest charging pressures, gauge Pa.</summary>
        public const double Russian394LowestCharging = 4.8 * Air.Bar, Russian394HighestCharging = 6.5 * Air.Bar;

        /// <summary>The No. 394's equalizing reservoir charging port in II, mm (set by the tests to 30 to 40 s from 0 to 5.0 bar).</summary>
        public const double Russian394ChargeBore = 1.6;

        /// <summary>The No. 394's service exhaust in V, mm (set by the tests to 5.0 to 4.0 bar in 4 to 5 s).</summary>
        public const double Russian394ServiceBore = 2.55;

        /// <summary>The No. 394's slow service exhaust in VA, mm (set by the tests to 5.0 to 4.5 bar in 15 to 20 s).</summary>
        public const double Russian394SlowBore = 0.9;

        /// <summary>The H-6's warning port bore, mm (inferred).</summary>
        public const double WarningBore = 1.3;

        /// <summary>The H-6's service exhaust bore, mm (set by the tests to its 0.17 bar/s).</summary>
        public const double H6ServiceBore = 1.85;
    }

    /// <summary>
    /// A self-lapping driver's brake valve: the handle sets the equalizing
    /// reservoir, and a relay valve feeds the pipe from the main reservoir
    /// or exhausts it until the pipe at the engine matches. On a long train
    /// the relay's capacity and the pipe's friction, not the handle, set how
    /// fast the rear follows.
    /// </summary>
    public sealed class DriverBrakeValve
    {
        private readonly DriverBrakeValveSpec spec;

        // Whether the last step's position applied the train, and how long the overcharge's let-down has waited for a
        // release since (NaN: not waiting).
        private bool wasApplying;
        // Whether the overcharge over the stroke's low-pressure overcharge is a filling stroke's surge, let down fast, rather
        // than Angleichen's, let down slowly.
        private bool surging;
        private double releaseHeldFor = double.NaN;

        public DriverBrakeValve(DriverBrakeValveSpec spec = null)
        {
            this.spec = spec ?? new DriverBrakeValveSpec();
            EqualizingReservoir = new Chamber(this.spec.EqualizingVolume);
        }

        public DriverBrakeValveSpec Spec => spec;

        public Chamber EqualizingReservoir { get; }

        public DriverValvePosition Position { get; set; } = DriverValvePosition.Running;

        /// <summary>The reduction under running asked for in <see cref="DriverValvePosition.Service"/>, Pa, up to full service.</summary>
        public double ServiceReduction { get; set; }

        /// <summary>Whether the valve is cut in. A cut-out valve leaves the pipe alone, as on a trailing engine.</summary>
        public bool CutIn { get; set; } = true;

        /// <summary>The overcharge still to let down, Pa.</summary>
        public double OverchargeLeft { get; private set; }

        /// <summary>
        /// Whether the Angleichen button is held: in running, the overcharge
        /// rises at <see cref="DriverBrakeValveSpec.AdjustRate"/> to
        /// <see cref="DriverBrakeValveSpec.AdjustLimit"/>, and isn't let down
        /// meanwhile. Ignored on a valve without it and in other positions.
        /// </summary>
        public bool Adjusting { get; set; }

        /// <summary>The air fed into the pipe in the last step, kg/s.</summary>
        public double FeedFlow { get; private set; }

        /// <summary>The air let out of the pipe in the last step, kg/s.</summary>
        public double ExhaustFlow { get; private set; }

        /// <summary>The pressure the equalizing reservoir is set to, Pa absolute.</summary>
        public double EqualizingTarget
        {
            get
            {
                var running = Air.Atmosphere + spec.Running;
                switch (Position)
                {
                    case DriverValvePosition.Fill:
                        return running + Math.Max(spec.Overcharge, OverchargeLeft);
                    case DriverValvePosition.Service:
                        return running + OverchargeLeft - Math.Max(spec.MinimumReduction, Math.Min(spec.FullService, ServiceReduction));
                    case DriverValvePosition.Emergency:
                    case DriverValvePosition.Apply:
                    case DriverValvePosition.SlowApply:
                        return Air.Atmosphere;
                    case DriverValvePosition.Lap:
                    case DriverValvePosition.LapWithoutFeed:
                        return EqualizingReservoir.Pressure;
                    default:
                        // Running, and the H-6's holding, which feeds the pipe as running does.
                        return running + OverchargeLeft;
                }
            }
        }

        /// <summary>Sets the overcharge still to let down, Pa, as saved.</summary>
        public void RestoreOvercharge(double overcharge) =>
            OverchargeLeft = Math.Max(0, Math.Min(Math.Max(spec.Overcharge, spec.LetsDownRelease || spec.StrokeLetDown > 0 ? spec.FillLimit : 0), overcharge));

 public void TakeOver(double pipe)
        {
            ChargeTo(pipe);
            RestoreOvercharge(pipe - (Air.Atmosphere + spec.Running));
        }

        /// <summary>Charges the equalizing reservoir to running, as on an engine found charged.</summary>
        public void ChargeTo(double pressure)
        {
            EqualizingReservoir.Pressure = pressure;
            OverchargeLeft = 0;
            releaseHeldFor = double.NaN;
            surging = false;
        }

        /// <summary>Advances the valve <paramref name="dt"/> s between <paramref name="mainReservoir"/> and its engine's section of <paramref name="pipe"/>.</summary>
        public void Step(Chamber mainReservoir, Chamber pipe, double dt)
        {
            FeedFlow = 0;
            ExhaustFlow = 0;
            if (!CutIn)
                return;

            var running = Air.Atmosphere + spec.Running;
            var er = EqualizingReservoir;
            var applying = Position == DriverValvePosition.Service || Position == DriverValvePosition.Apply
                || Position == DriverValvePosition.SlowApply || Position == DriverValvePosition.Emergency;
            // Released from an application while an overcharge stands: its let-down waits until the pipe at the engine is
            // back at the reference, so the cars that hold the overcharge in their control reservoirs see it and let go.
            if (spec.StrokeLetDown > 0 && wasApplying && !applying && OverchargeLeft > 0)
                releaseHeldFor = 0;
            wasApplying = applying;
            if (!double.IsNaN(releaseHeldFor))
            {
                releaseHeldFor += dt;
                var back = pipe.Pressure >= running + OverchargeLeft - spec.ReleaseHoldBand
                    && er.Pressure >= running + OverchargeLeft - spec.ReleaseHoldBand;
                if (applying || back || OverchargeLeft <= 0 || releaseHeldFor > spec.ReleaseHoldLimit)
                    releaseHeldFor = double.NaN;
            }
            var letDownHeld = !double.IsNaN(releaseHeldFor);
            switch (Position)
            {
                case DriverValvePosition.Fill:
                    if (spec.EqualizingFollowsPipe)
                    {
                        // Chamber D from the main reservoir through port j; running lets down what release put in the pipe.
                        spec.EqualizingCharge.PassOneWay(mainReservoir, er, dt, running + spec.FillLimit);
                        OverchargeLeft = Math.Max(spec.Overcharge, Math.Min(spec.FillLimit, pipe.Pressure - running));
                    }
                    else if (spec.LetsDownRelease)
                    {
                        // The equalizing reservoir charges with the pipe, so running lets down what release put in from where it stands.
                        spec.FillPort.PassOneWay(pipe, er, dt, running + spec.FillLimit);
                        OverchargeLeft = Math.Max(spec.Overcharge, Math.Min(spec.FillLimit, er.Pressure - running));
                    }
                    else if (spec.StrokeLetDown > 0)
                    {
                        // The equalizing reservoir rises with the stroke, so running brings the surge down from where it
                        // stands, at StrokeLetDown, before the overcharge comes down slowly.
                        spec.FillPort.PassOneWay(pipe, er, dt, running + spec.FillLimit);
                        OverchargeLeft = Math.Max(spec.Overcharge, Math.Min(spec.FillLimit, er.Pressure - running));
                        surging = true;
                    }
                    else
                        OverchargeLeft = spec.Overcharge;
                    break;
                case DriverValvePosition.Running:
                case DriverValvePosition.Holding:
                    if (Adjusting && spec.AdjustRate > 0)
                    {
                        // Up to its limit; a stroke's surge over it still comes down as it would.
                        if (OverchargeLeft < spec.AdjustLimit)
                        {
                            OverchargeLeft = Math.Min(spec.AdjustLimit, OverchargeLeft + spec.AdjustRate * dt);
                            surging = false;
                        }
                        else if (OverchargeLeft > spec.AdjustLimit && spec.StrokeLetDown > 0)
                            OverchargeLeft = Math.Max(spec.AdjustLimit, OverchargeLeft - spec.StrokeLetDown * dt);
                        releaseHeldFor = double.NaN;
                        break;
                    }
                    if (letDownHeld)
                        break;
                    if (surging && OverchargeLeft > spec.Overcharge && spec.StrokeLetDown > 0)
                        OverchargeLeft = Math.Max(spec.Overcharge, OverchargeLeft - spec.StrokeLetDown * dt);
                    else
                    {
                        surging = false;
                        OverchargeLeft = Math.Max(0, OverchargeLeft - spec.OverchargeLetDown * dt);
                    }
                    break;
                case DriverValvePosition.Lap when spec.LetsDownRelease:
                case DriverValvePosition.LapWithoutFeed when spec.LetsDownRelease:
                    // Lapped, an overcharge stands with the equalizing reservoir, and running lets it down from there.
                    OverchargeLeft = Math.Max(0, Math.Min(spec.FillLimit, er.Pressure - running));
                    break;
                default:
                    if (spec.LetsDownRelease)
                        OverchargeLeft = 0;
                    // A stroke's surge still coming down goes at once: a reduction is made from the overcharge the cars'
                    // control reservoirs hold, not from above it.
                    else if (spec.StrokeLetDown > 0)
                    {
                        OverchargeLeft = Math.Min(OverchargeLeft, spec.Overcharge);
                        surging = false;
                    }
                    break;
            }

            // Chamber D in running and holding: joined to the pipe, which the feed valve feeds to its setting (and lets an
            // overcharge down with it).
            var followsPipe = spec.EqualizingFollowsPipe
                && (Position == DriverValvePosition.Running || Position == DriverValvePosition.Holding);
            var target = EqualizingTarget;
            if (followsPipe)
                spec.EqualizingPort.Pass(pipe, er, dt);
            else if (spec.EqualizingFollowsPipe && Position == DriverValvePosition.Fill)
            {
                // Charged through port j above.
            }
            else if (er.Pressure < target)
                spec.EqualizingCharge.PassOneWay(mainReservoir, er, dt, target);
            else if (er.Pressure > target)
            {
                var port = Position == DriverValvePosition.Emergency ? spec.EmergencyPort
                    : Position == DriverValvePosition.SlowApply ? spec.SlowExhaust
                    : spec.EqualizingExhaust;
                port.Vent(er, dt, target);
            }

            var pipeBefore = pipe.Mass;
            if (Position == DriverValvePosition.Emergency)
            {
                spec.EmergencyPort.Vent(pipe, dt);
            }
            else if (Position == DriverValvePosition.LapWithoutFeed)
            {
                // III: the pipe cut off from both; nothing passes.
            }
            else
            {
                if (Position == DriverValvePosition.Fill)
                    spec.FillPort.PassOneWay(mainReservoir, pipe, dt, Air.Atmosphere + spec.Running + spec.FillLimit);
                // The H-6 lapped or in service only exhausts the pipe; it feeds it in running, holding, and release.
                var supply = spec.MaintainsInLap
                    || (Position != DriverValvePosition.Lap && Position != DriverValvePosition.Apply && Position != DriverValvePosition.SlowApply);
                // The H-6's feed valve in running and holding feeds the pipe only up to its setting; an overcharge from release
                // comes down slowly, as running lets it down (LetsDownRelease).
                if (followsPipe)
                    Relay(mainReservoir, pipe, dt, running, exhaust: false, supply);
                Relay(mainReservoir, pipe, dt, followsPipe ? target : er.Pressure, exhaust: Position != DriverValvePosition.Fill, supply && !followsPipe);
            }
            var change = (pipe.Mass - pipeBefore) / dt;
            if (change > 0)
                FeedFlow = change;
            else
                ExhaustFlow = -change;

            // The H-6's warning port blows the feed valve's air away for as long as the handle stands in release.
            if (Position == DriverValvePosition.Fill && spec.WarningPort.IsOpen)
            {
                var blown = spec.WarningPort.MassFlow(Math.Min(mainReservoir.Pressure, running), Air.Atmosphere) * dt;
                blown = Math.Min(blown, Math.Max(0, -mainReservoir.MassToReach(Air.Atmosphere)));
                mainReservoir.Mass -= blown;
                ExhaustFlow += blown / dt;
            }
        }

        // The relay holds the pipe to reference: the equalizing reservoir, or the H-6's feed valve setting in running and holding.
        private void Relay(Chamber mainReservoir, Chamber pipe, double dt, double reference, bool exhaust, bool supply = true)
        {
            var error = pipe.Pressure - reference;
            var opening = (Math.Abs(error) - spec.RelayDeadBand) / spec.RelayBand;
            if (opening <= 0)
                return;
            if (error < 0)
            {
                if (supply)
                    spec.RelaySupply.Opened(opening).PassOneWay(mainReservoir, pipe, dt, reference);
            }
            else if (exhaust)
                spec.RelayExhaust.Opened(opening).Vent(pipe, dt, reference);
        }
    }
}
