#nullable disable
using System;

namespace PhysxSimulationRework.BrakeModel.Core
{
    /// <summary>The sizes of an engine's own brake (inferred unless noted; checked by the tests).</summary>
    public sealed class LocomotiveBrakeSpec
    {
        /// <summary>The main reservoir, m³. The game gives each engine's; 1,000 L is the stock steam engines'.</summary>
        public double MainReservoirVolume { get; set; } = 1.0;

        /// <summary>The engine's brake cylinders together, m³.</summary>
        public double CylinderVolume { get; set; } = 0.03;

        /// <summary>The independent brake's full application, gauge Pa: the same 3.8 bar as the automatic.</summary>
        public double IndependentMaximum { get; set; } = 3.8 * Air.Bar;

        /// <summary>
        /// A self-lapping independent's pressures at its applied positions, gauge Pa, from the first to full: the No. 254's
        /// III to VI. The released position is the handle's 0 and the others follow at even steps to 1, joined straight
        /// between. Null for a handle whose travel runs straight from nothing to <see cref="IndependentMaximum"/>.
        /// </summary>
        public double[] IndependentSteps { get; set; }

        /// <summary>The relay's supply from the main reservoir to the cylinders (set to fill in about 4 s, Passenger timing).</summary>
        public Orifice CylinderSupply { get; set; } = new Orifice(5.5);

 public Orifice CylinderExhaust { get; set; } = new Orifice(8.5);

        /// <summary>
        /// The dead-engine feed: a choke and check valve from the brake pipe
        /// into the main reservoir, so an engine hauled dead, or standing cold
        /// in a charged train, gets air for its brakes from the train (inferred
        /// bore; the game's own brake refills the reservoir from the pipe the
        /// same way, <c>SimulateCompressor</c>).
        /// </summary>
        public Orifice DeadEngineFeed { get; set; } = new Orifice(3.2);

        /// <summary>
        /// The engine's distributor for the automatic brake. Its cylinder is
        /// only the relay's pilot, so it is small, and it runs in Passenger:
        /// its chokes set the engine's automatic application and release
        /// times, which the relay follows.
        /// </summary>
        public UicDistributorSpec Distributor { get; set; } = new UicDistributorSpec
        {
            AuxiliaryReservoirVolume = 0.05,
            CylinderVolume = 0.002,
            ApplyPassenger = new Orifice(2.0),
            ReleasePassenger = new Orifice(1.05),
        };

        /// <summary>
        /// Whether the engine's automatic brake is the E-T's No. 6 distributing
        /// valve, worked through the H-6: it applies with the reduction, but
        /// releases only with the automatic handle in running, and then all at
        /// once (Wood pp. 103, 115: "graduated off" only with the independent).
        /// In release, holding, and lap it stays applied as the train releases
        /// (Wood pp. 140, 142). Otherwise the engine follows its distributor,
        /// graduated, as a European engine does.
        /// </summary>
        public bool HoldsAutomaticBrake { get; set; }

        /// <summary>
        /// Whether the engine's automatic brake can be bailed off graduated
        /// (<see cref="LocomotiveBrake.BailOffBy"/>): European engines (where a
        /// quick click still bails in full and holding graduates it off) and
        /// American E-T engines (where the S-6's release position graduates it
        /// off). American 26-L diesels keep full bail-off only.
        /// </summary>
        public bool GraduatedBail { get; set; } = true;

        /// <summary>
        /// The engine's cylinders in an emergency, gauge Pa: its full service,
        /// unless the equipment gives more. The No. 6 equalizes "at 65 pounds
        /// instead of the 50 pounds obtainable at full service" (Wood p. 91).
        /// </summary>
        public double EmergencyCylinder { get; set; } = 3.8 * Air.Bar;

        /// <summary>
        /// The engine's cylinders in an emergency made by its own brake valve,
        /// gauge Pa: the No. 6's maintaining port "raises the latter pressure
        /// to 68 pounds", its safety valve's setting (Wood p. 91).
        /// </summary>
        public double OwnEmergencyCylinder { get; set; } = 3.8 * Air.Bar;

        /// <summary>A reduction past this, Pa, is an emergency (well past full service's 1.5 bar).</summary>
        public double EmergencyReduction { get; set; } = 2.5 * Air.Bar;

 public bool ManualLapIndependent { get; set; }

 public Orifice SlowApplication { get; set; } = new Orifice(0.77);

        /// <summary>
        /// The S-6's quick application port: "a larger port ... a sudden and
        /// heavy application" (Wood p. 138). Inferred: the full 45 lb in about 2 s.
        /// </summary>
        public Orifice QuickApplication { get; set; } = new Orifice(1.6);

        /// <summary>
        /// The way out for the application chamber in running: the
        /// distributing valve's release pipe through the S-6 and the H-6's
        /// running position to the air (ICS p. 146). The held automatic goes
        /// out the same way (<see cref="LocomotiveBrake.HeldAutomatic"/>).
        /// Inferred: the full 45 lb out in about 4 s, slower than the
        /// cylinders can follow, so lap catches them where they stand.
        /// </summary>
        public Orifice IndependentRelease { get; set; } = new Orifice(2.4);

        /// <summary>The application chamber the S-6 fills, m³ (inferred).</summary>
        public double ApplicationChamberVolume { get; set; } = 0.002;

        /// <summary>
        /// Whether the air pump's governor is the E-T's duplex governor: in
        /// running and holding it holds the main reservoir "only 20 pounds or so
        /// in excess of that in the brake pipe", and in lap and the application
        /// positions lets it rise to 110 pounds (Wood pp. 208, 265; ICS
        /// pp. 102, 106). Otherwise the game's own governor runs it.
        /// </summary>
        public bool DuplexGovernor { get; set; }

        /// <summary>The duplex governor's excess pressure over the pipe, Pa: 20 psi.</summary>
        public double ExcessPressure { get; set; } = 1.4 * Air.Bar;

        /// <summary>The duplex governor's maximum-pressure head, gauge Pa: 110 psi.</summary>
        public double GovernorMaximum { get; set; } = 7.6 * Air.Bar;

        /// <summary>How far under its setting the governor starts the pump again, Pa (inferred: about 3 psi).</summary>
        public double GovernorDifferential { get; set; } = 0.2 * Air.Bar;

        /// <summary>
        /// An American diesel's 26-L: the distributor that stands for its
        /// automatic brake charges only to the working pressure, as American
        /// valves have no low-pressure overcharge.
        /// </summary>
        public static LocomotiveBrakeSpec American()
        {
            var spec = new LocomotiveBrakeSpec { GraduatedBail = false };
            spec.Distributor.ControlReservoirLimit = UicDistributorSpec.RunningLimit;
            return spec;
        }

        /// <summary>
        /// An American steam engine's E-T equipment (Wood; ICS): the No. 6
        /// distributing valve held through release and holding, its emergency
        /// at 65 and 68 lb, the S-6 independent from a 45 lb reducing valve
        /// (Wood p. 181), the duplex governor, and a dead-engine feed through a
        /// choke "about 1/16-inch diameter" (Wood p. 275). The distributing
        /// valve has no quick service on the pipe: "the venting of brake pipe
        /// air is not included as an emergency feature" (Wood p. 56).
        /// </summary>
        public static LocomotiveBrakeSpec EtSteam()
        {
            var spec = new LocomotiveBrakeSpec
            {
                HoldsAutomaticBrake = true,
                ManualLapIndependent = true,
                EmergencyCylinder = 4.5 * Air.Bar,
                OwnEmergencyCylinder = 4.7 * Air.Bar,
                IndependentMaximum = 3.1 * Air.Bar,
                DuplexGovernor = true,
                DeadEngineFeed = new Orifice(1.6),
                CylinderSupply = new Orifice(8.0),
                CylinderExhaust = new Orifice(12.0),
            };
            spec.Distributor.QuickService = new Orifice(0);
            spec.Distributor.ControlReservoirLimit = UicDistributorSpec.RunningLimit;
            return spec;
        }

 public static LocomotiveBrakeSpec Russian254() => new LocomotiveBrakeSpec
        {
            IndependentMaximum = Russian254Steps[Russian254Steps.Length - 1],
            IndependentSteps = (double[])Russian254Steps.Clone(),
        };

        /// <summary>The No. 254's handle positions: I, sprung bail-off; II, running; III to VI, applied.</summary>
        public const int Matrosov254Notches = 6;

        /// <summary>Whether a No. 254 handle at <paramref name="handle"/>, 0 to 1 over its six notches, stands in I, bail-off.</summary>
        public static bool Matrosov254InBailOff(double handle) => handle < 0.1;

        /// <summary>
        /// The No. 254's travel for <see cref="IndependentFor"/>, 0 in II to 1 in VI, from its handle at
        /// <paramref name="handle"/>, 0 to 1 over its six notches (I at 0, II at 0.2, VI at 1); I reads as II.
        /// </summary>
        public static double Matrosov254Travel(double handle) =>
            double.IsNaN(handle) ? 0 : Math.Max(0, Math.Min(1, (handle - 0.2) / 0.8));

        /// <summary>The No. 254's III, IV, V, and VI, gauge Pa: the middle of each of KirVeliky's ranges.</summary>
        public static readonly double[] Russian254Steps = { 1.15 * Air.Bar, 1.85 * Air.Bar, 2.85 * Air.Bar, 3.9 * Air.Bar };

        /// <summary>The independent's application, gauge Pa, for its handle at <paramref name="handle"/>, 0 released to 1 full.</summary>
        public double IndependentFor(double handle)
        {
            var v = double.IsNaN(handle) ? 0 : Math.Max(0, Math.Min(1, handle));
            var steps = IndependentSteps;
            if (steps == null || steps.Length == 0)
                return IndependentMaximum * v;
            // Released at 0, then each step at an even share of the travel, joined straight between.
            var at = v * steps.Length;
            var i = (int)Math.Floor(at);
            if (i >= steps.Length)
                return steps[steps.Length - 1];
            var below = i == 0 ? 0 : steps[i - 1];
            return below + (steps[i] - below) * (at - i);
        }
    }

    /// <summary>
    /// An engine's brake: its main reservoir, the driver's brake valve if it
    /// has one, and its own cylinders. A relay valve fills the cylinders from
    /// the main reservoir to the greater of the automatic brake's demand, the
    /// pressure in the engine's own distributor's small pilot cylinder, and
    /// the independent's.
    /// A bail-off takes the automatic part away, as Realistic Firing's does.
    /// The relay only holds or vents toward that demand, so a cylinder the
    /// game forced on (a train found standing braked) stays on while the
    /// main reservoir is too low to fill it.
    /// </summary>
    public sealed class LocomotiveBrake
    {
        private readonly LocomotiveBrakeSpec spec;

        public LocomotiveBrake(LocomotiveBrakeSpec spec = null, DriverBrakeValve driverValve = null)
        {
            this.spec = spec ?? new LocomotiveBrakeSpec();
            MainReservoir = new Chamber(this.spec.MainReservoirVolume);
            Cylinder = new Chamber(this.spec.CylinderVolume);
            Distributor = new UicDistributor(this.spec.Distributor) { Mode = BrakingMode.Passenger };
            DriverValve = driverValve;
            IndependentChamber = new Chamber(this.spec.ApplicationChamberVolume);
        }

        public LocomotiveBrakeSpec Spec => spec;

        public Chamber MainReservoir { get; }

        public Chamber Cylinder { get; }

        public UicDistributor Distributor { get; }

        /// <summary>The driver's brake valve, or null on an engine without one.</summary>
        public DriverBrakeValve DriverValve { get; }

        /// <summary>The independent brake handle, 0 released to 1 full; on the S-6, its positions (<see cref="IndependentAt"/>).</summary>
        public double Independent { get; set; }

        /// <summary>Where the S-6's handle stands (<see cref="LocomotiveBrakeSpec.ManualLapIndependent"/>).</summary>
        public IndependentPosition IndependentAt => PositionOf(Independent);

 public static IndependentPosition PositionOf(double handle) =>
            handle < 0.375 ? IndependentPosition.Running
            : handle < 0.625 ? IndependentPosition.Lap
            : handle < 0.875 ? IndependentPosition.SlowApplication
            : IndependentPosition.QuickApplication;

        /// <summary>Whether an S-6 handle at <paramref name="handle"/> stands in release, the notch below running (<see cref="PositionOf"/>).</summary>
        public static bool InRelease(double handle) => handle < 0.125;

        /// <summary>Whether the independent counts as held in release now: a bail held (<see cref="BailOffBy"/>), as the S-6 in release does.</summary>
        public bool HeldInRelease => bailing > 0;

        /// <summary>The independent's air in the distributing valve's application chamber, on the S-6.</summary>
        public Chamber IndependentChamber { get; }

        /// <summary>The independent's application, gauge Pa: the S-6's held air, or the self-lapping handle's.</summary>
        public double IndependentCylinder { get; private set; }

        /// <summary>
        /// Whether the application chamber can let its air out in running:
        /// the distributing valve released and the H-6 in running (or no valve
        /// of its own working). "The locomotive brakes ... can be released by
        /// placing the independent brake valve in running position" only "if
        /// the automatic brake valve is also in running position" (Wood p. 136;
        /// ICS p. 146).
        /// </summary>
        public bool ReleasePipeOpen => LetsAutomaticGoAtValve && !Distributor.Applied;

        /// <summary>The automatic application bailed off, gauge Pa.</summary>
        public double BailedOff { get; set; }

 public double HeldAutomatic { get; set; }

        // Whether the automatic handle lets an E-T engine's brake go: in running, or with no valve of its own working (a trailing or dead engine).
        private bool LetsAutomaticGoAtValve => DriverValve == null || !DriverValve.CutIn || DriverValve.Position == DriverValvePosition.Running;

        // And the S-6 in running too: in lap and the application positions it blanks the release pipe, "the locomotive brake
        // could not be released by returning the automatic brake valve handle to running position until the independent brake
        // valve should be replaced in running position also" (Wood p. 137).
        private bool LetsAutomaticGo => LetsAutomaticGoAtValve && (!spec.ManualLapIndependent || IndependentAt == IndependentPosition.Running);

        // The automatic application standing, gauge Pa, before any bail.
        private double StandingAutomatic => spec.HoldsAutomaticBrake ? HeldAutomatic : Math.Max(Distributor.Applied ? Distributor.TargetCylinder : 0, Pilot);

        /// <summary>
        /// The engine's own bleed valve, pulled (the game's brake cylinder
        /// release on the engine; tiserth, 2026-11-06): the engine lets go of
        /// the automatic application and the train stays applied, as a car's
        /// bleed lets that car go. Its distributor's release valve vents the
        /// control reservoir until it releases, as on a car. On the E-T, whose
        /// No. 6 distributing valve holds the application in its application
        /// chamber until the automatic handle is in running, a pull lets that
        /// out too, as a bail-off does, leaving the independent's own: before,
        /// the pull did nothing for an E-T engine. A further reduction applies
        /// it again by that much, and a release clears it.
        /// </summary>
        public void PullRelease()
        {
            Distributor.PullRelease();
            if (spec.HoldsAutomaticBrake)
                BailedOff = Math.Max(BailedOff, HeldAutomatic);
        }

        /// <summary>
        /// Bails off the independent (Realistic Firing's rules, its design
        /// "Bailing off", 2026-10-16): the engine lets go of all the automatic
        /// application then on, the train's brakes staying applied. It stays
        /// released while the application holds; a further reduction applies
        /// it again by that much; a release clears the bail. Returns what was
        /// bailed, gauge Pa (0: nothing to bail).
        /// </summary>
        public double BailOff()
        {
            var vented = VentIndependent(double.PositiveInfinity);
            // Nothing stands to bail. An engine still letting go in running has: its cylinders follow the pilot down for
            // some seconds after its distributor has released.
            if (!Distributor.Applied && !(StandingAutomatic > 0))
                return vented;
            // In the engine's own emergency on the E-T it lets off only for the moment it's held (BailHold).
            bailing = Math.Max(bailing, BailHold);
            var standing = StandingAutomatic;
            var bailed = Math.Max(0, standing - BailedOff);
            BailedOff = standing;
            return Math.Max(bailed, vented);
        }

        /// <summary>
        /// Bails off up to <paramref name="amount"/> gauge Pa of the automatic
        /// application, graduated, as holding the independent in release does
        /// on an E-T or European engine: what's left stays until a further
        /// reduction adds to it or a release clears it (Wood p. 120).
        /// Returns what was bailed, gauge Pa. The independent counts as held in
        /// release for <paramref name="hold"/> s; an amount of 0 only keeps it
        /// held.
        /// </summary>
        public double BailOffBy(double amount, double hold = BailHold)
        {
            // Held in release, even with nothing more to let out: in the engine's own emergency the bail lasts while it's held.
            bailing = Math.Max(bailing, hold);
            if (amount <= 0)
                return 0;
            // The S-6 in release lets the whole application chamber out: its own air as well as the automatic's.
            var vented = VentIndependent(amount);
            var standing = StandingAutomatic;
            var was = BailedOff;
            BailedOff = Math.Min(standing, BailedOff + amount);
            return Math.Max(Math.Max(0, BailedOff - was), vented);
        }

        // Lets up to amount, gauge Pa, of the S-6's air out of the application chamber; returns what went.
        private double VentIndependent(double amount)
        {
            if (!spec.ManualLapIndependent)
                return 0;
            var was = Math.Max(0, IndependentChamber.Pressure - Air.Atmosphere);
            var now = Math.Max(0, was - amount);
            IndependentChamber.Pressure = Air.Atmosphere + now;
            IndependentCylinder = Math.Min(IndependentCylinder, now);
            return was - now;
        }

        /// <summary>
        /// How long, in s, a bail counts as the independent still held in
        /// release after its last <see cref="BailOffBy"/> or
        /// <see cref="BailOff"/>: this game's lever calls once a frame while
        /// it's held. Another player's comes over the network, with a longer
        /// hold (<paramref name="hold"/> of <see cref="BailOffBy"/>).
        /// </summary>
        public const double BailHold = 0.25;

        /// <summary>The independent let go of release: in the engine's own emergency, the maintaining port puts the bail back at once.</summary>
        public void EndBail() => bailing = 0;

        // The time left, s, that the independent counts as held in release.
        private double bailing;

        /// <summary>Whether the engine's automatic brake stands applied (held, on an E-T engine).</summary>
        public bool AutomaticApplied => spec.HoldsAutomaticBrake ? HeldAutomatic > 0 : Distributor.Applied;

        /// <summary>
        /// The duplex governor's setting now, gauge Pa, or NaN where the game's
        /// governor runs the pump: the pipe at the engine plus the excess
        /// pressure in running and holding (so charging an empty train, "the
        /// air pump will stop working" until the main reservoir has come down
        /// near the pipe, Wood p. 228); release's 20 lb over the feed valve,
        /// where main reservoir and pipe "would have equalized at 90 pounds"
        /// (p. 265); and the maximum head in lap, service, and emergency, or
        /// with no valve of its own working.
        /// </summary>
        public double GovernorSetting(Chamber pipe)
        {
            if (!spec.DuplexGovernor)
                return double.NaN;
            var valve = DriverValve;
            if (valve == null || !valve.CutIn)
                return spec.GovernorMaximum;
            switch (valve.Position)
            {
                case DriverValvePosition.Running:
                case DriverValvePosition.Holding:
                    return Math.Min(spec.GovernorMaximum, Math.Max(0, pipe.Pressure - Air.Atmosphere) + spec.ExcessPressure);
                case DriverValvePosition.Fill:
                    return Math.Min(spec.GovernorMaximum, valve.Spec.Running + spec.ExcessPressure);
                default:
                    return spec.GovernorMaximum;
            }
        }

        // The automatic demand: the distributor's pilot cylinder, gauge Pa.
        private double Pilot => Math.Max(0, Distributor.Cylinder.Pressure - Air.Atmosphere);

        // Whether the distributor stood applied last step: a new application after a release starts without a bail.
        private bool wasApplied = true;

        /// <summary>The compressor's free air delivery, kg/s, into the main reservoir.</summary>
        public double CompressorFlow { get; set; }

        /// <summary>The automatic brake's demand on the engine after any bail, gauge Pa.</summary>
        public double AutomaticCylinder { get; private set; }

        /// <summary>The cylinder pressure the relay holds toward, gauge Pa.</summary>
        public double TargetCylinder { get; private set; }

        /// <summary>The air the relay put into the cylinders in the last step, kg/s.</summary>
        public double FillFlow { get; private set; }

        /// <summary>The air let out of the cylinders in the last step, kg/s.</summary>
        public double ExhaustFlow { get; private set; }

        /// <summary>The air taken from the main reservoir in the last step, kg/s, not counting the compressor.</summary>
        public double MainReservoirDraw { get; private set; }

        /// <summary>Advances the engine's brake <paramref name="dt"/> s against its section of <paramref name="pipe"/>.</summary>
        public void Step(Chamber pipe, double dt)
        {
            MainReservoir.Mass += CompressorFlow * dt;
            spec.DeadEngineFeed.PassOneWay(pipe, MainReservoir, dt);
            var before = MainReservoir.Mass;
            DriverValve?.Step(MainReservoir, pipe, dt);
            Distributor.Step(pipe, dt);

            // A release clears the bail; a partial release shrinks it with the application, as Realistic Firing's does. The pilot
            // comes down at the Passenger release time, so the bail comes down with it, never under it: the engine stays off.
            var pilot = Pilot;
            if (Distributor.Applied && !wasApplied)
            {
                // A held E-T brake keeps what wasn't bailed: the bail emptied its application chamber.
                HeldAutomatic = Math.Max(0, HeldAutomatic - BailedOff);
                BailedOff = 0;
            }
            wasApplied = Distributor.Applied;
            double automatic;
            if (spec.HoldsAutomaticBrake)
            {
                // The No. 6: applied with the reduction, never graduated off; released by the pipe, it lets go only with the
                // automatic handle in running, and then at once.
                if (Distributor.Applied)
                    HeldAutomatic = Math.Max(HeldAutomatic, pilot);
                else if (LetsAutomaticGo)
                    HeldAutomatic = VentReleasePipe(HeldAutomatic, dt);
                var own = DriverValve != null && DriverValve.CutIn && DriverValve.Position == DriverValvePosition.Emergency;
                if (Distributor.Applied && Distributor.ControlReservoir.Pressure - pipe.Pressure > spec.EmergencyReduction)
                    HeldAutomatic = Math.Max(HeldAutomatic, own ? spec.OwnEmergencyCylinder : spec.EmergencyCylinder);
                // In the engine's own emergency the H-6's maintaining port puts back what the independent lets out as soon as
                // it's no longer held in release (Wood p. 120): a bail lasts only while the lever is held.
                if (own && bailing <= 0)
                    BailedOff = 0;
                BailedOff = Math.Max(0, Math.Min(BailedOff, HeldAutomatic));
                automatic = Math.Max(0, HeldAutomatic - BailedOff);
            }
            else
            {
                BailedOff = Math.Max(0, Math.Min(BailedOff, Distributor.Applied ? Math.Max(Distributor.TargetCylinder, pilot) : pilot));
                automatic = Math.Max(0, pilot - BailedOff);
            }
            // On any engine the independent counts as held in release only for a moment after its last bail.
            bailing = Math.Max(0, bailing - dt);
            var independent = spec.ManualLapIndependent ? StepIndependent(dt) : spec.IndependentFor(Independent);
            IndependentCylinder = independent;
            AutomaticCylinder = automatic;
            TargetCylinder = Math.Max(automatic, independent);
            var target = Air.Atmosphere + TargetCylinder;

            ExhaustFlow = 0;
            FillFlow = 0;
            if (Cylinder.Pressure < target)
                FillFlow = spec.CylinderSupply.PassOneWay(MainReservoir, Cylinder, dt, target) / dt;
            else if (Cylinder.Pressure > target)
                ExhaustFlow = spec.CylinderExhaust.Vent(Cylinder, dt, target) / dt;
            MainReservoirDraw = (before - MainReservoir.Mass) / dt;
        }

        // The application chamber standing in for the held automatic as it goes out through the release pipe.
        private Chamber releasing;

        // Lets the held automatic, gauge Pa, out through the release pipe for dt s; returns what's left, nothing once it's
        // all but gone (the flow dies away near the atmosphere).
        private double VentReleasePipe(double held, double dt)
        {
            releasing = releasing ?? new Chamber(spec.ApplicationChamberVolume);
            releasing.Pressure = Air.Atmosphere + held;
            spec.IndependentRelease.Vent(releasing, dt);
            var left = Math.Max(0, releasing.Pressure - Air.Atmosphere);
            return left < ReleasedBelow ? 0 : left;
        }

        // A held automatic under this, gauge Pa, counts as released.
        private const double ReleasedBelow = 0.005 * Air.Bar;

        // The S-6 for dt s: reducing-valve air in through the slow or quick port, up to the valve's 45 lb; held in lap; let out in
        // running through the release pipe when it's open. Returns the independent's application, gauge Pa.
        private double StepIndependent(double dt)
        {
            var reducing = Air.Atmosphere + spec.IndependentMaximum;
            switch (IndependentAt)
            {
                case IndependentPosition.SlowApplication:
                    spec.SlowApplication.PassOneWay(MainReservoir, IndependentChamber, dt, reducing);
                    break;
                case IndependentPosition.QuickApplication:
                    spec.QuickApplication.PassOneWay(MainReservoir, IndependentChamber, dt, reducing);
                    break;
                case IndependentPosition.Running:
                    if (ReleasePipeOpen)
                        spec.IndependentRelease.Vent(IndependentChamber, dt);
                    break;
            }
            return Math.Max(0, IndependentChamber.Pressure - Air.Atmosphere);
        }
    }

    /// <summary>The S-6 independent brake valve's handle positions past release, which is sprung back to running (ICS p. 145).</summary>
    public enum IndependentPosition
    {
        /// <summary>The release pipe open through to the automatic brake valve: the engine's brakes go with it in running.</summary>
        Running,

        /// <summary>Every port blanked: the application holds, and the automatic can't release the engine.</summary>
        Lap,

        /// <summary>Reducing-valve air into the application chamber through a very small port, for a fine application.</summary>
        SlowApplication,

        /// <summary>Through a larger port: a sudden, heavy application. Sprung back to slow application.</summary>
        QuickApplication,
    }
}
