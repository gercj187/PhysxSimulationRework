#nullable disable
using System;
using System.Collections.Generic;

namespace PhysxSimulationRework.BrakeModel.Core
{
    /// <summary>The braking mode a car's G/P lever selects (UIC 543).</summary>
    public enum BrakingMode
    {
        /// <summary>Goods: the cylinders fill in 18–30 s and release in 45–60 s, to keep a long train's couplers whole.</summary>
        Goods,

        /// <summary>Passenger: fill in 3–5 s, release in 15–20 s.</summary>
        Passenger,
    }

    /// <summary>The empty/loaded changeover lever on a freight car.</summary>
    public enum LoadSetting
    {
        Loaded,
        Empty,
    }

    /// <summary>
    /// The sizes and settings of a UIC car's brake: its reservoirs, cylinder,
    /// and the distributor's chokes and thresholds. The defaults are a
    /// two-axle-bogie freight car's. Each value's source is on it; the
    /// orifice bores are set to meet UIC 543's times and are checked by the
    /// tests, not taken from a drawing.
    /// </summary>
    public sealed class UicDistributorSpec
    {
        /// <summary>The control (command) reservoir, m³: 15 L (Pugi et al. 2004, the Westinghouse U).</summary>
        public double ControlReservoirVolume { get; set; } = 0.015;

        /// <summary>The auxiliary reservoir, m³: 125 L on a GS freight car (Pugi et al. 2004).</summary>
        public double AuxiliaryReservoirVolume { get; set; } = 0.150;   // PSR: 150 l

        /// <summary>The brake cylinder at working stroke with its pipe, m³ (inferred: a 16-inch cylinder).</summary>
        public double CylinderVolume { get; set; } = 0.016;

        /// <summary>The quick-service chamber the first stage vents the pipe into, m³ (inferred; sized for the pipe's drop to run down the train).</summary>
        public double QuickServiceVolume { get; set; } = 0.001;

        /// <summary>
        /// How far under the control reservoir the pipe must fall to apply,
        /// Pa (inferred). Together with
        /// <see cref="ControlFollowSeconds"/> it meets UIC 540: apply within
        /// 1.2 s of a 0.6 bar drop over 6 s, but not for 0.3 bar a minute.
        /// </summary>
        public double ApplyThreshold { get; set; } = 0.1 * Air.Bar;

        /// <summary>
        /// The time constant, s, with which the control reservoir follows the
        /// pipe through its charging choke while released (inferred, set by
        /// UIC 540's sensitivity and insensitivity as above).
        /// </summary>
        public double ControlFollowSeconds { get; set; } = 15;

 public double ControlReservoirLimit { get; set; } = 5.4 * Air.Bar;

        /// <summary>The control reservoir's limit at the working pressure alone, gauge Pa, for American equipment's distributors.</summary>
        public const double RunningLimit = 5.0 * Air.Bar;

        /// <summary>The pipe must come back within this of the control reservoir for the valve to release fully, Pa (inferred).</summary>
        public double ReleaseThreshold { get; set; } = 0.05 * Air.Bar;

        /// <summary>The pipe reduction that gives full service, Pa: 1.5 bar (UIC; Melzi and Grasso 2018).</summary>
        public double FullServiceReduction { get; set; } = 1.5 * Air.Bar;

        /// <summary>Full-service cylinder pressure, gauge Pa: 3.8 bar (UIC; Pugi et al. give 4.85 bar absolute).</summary>
        public double MaximumCylinder { get; set; } = 3.8 * Air.Bar;

        /// <summary>
        /// The cylinder pressure of an emergency, gauge Pa: a UIC distributor's
        /// is its full service (NaN). An American coach's graduated-release
        /// equipment gives more, as its triple valves did: an emergency
        /// "equalize[s] at about 60 lb … instead of at 50 lb" (ICS p. 184).
        /// </summary>
        public double EmergencyCylinder { get; set; } = double.NaN;

        /// <summary>A reduction past this, Pa, is an emergency (well past full service's 1.5 bar).</summary>
        public double EmergencyReduction { get; set; } = 2.5 * Air.Bar;

        /// <summary>
        /// An American passenger coach's graduated-release equipment at the
        /// game's 5 bar pipe (the 70 lb pipe of the PM and LN equipment; ICS
        /// pp. 223–239): graduated on and off, quick to apply and release
        /// (Passenger), full service at the freight car's 3.8 bar, and an
        /// emergency about a sixth higher, 4.4 bar: as high as its auxiliary
        /// reservoir, levelled with the cylinder, reaches.
        /// </summary>
        public static UicDistributorSpec AmericanCoach() => new UicDistributorSpec { EmergencyCylinder = 4.4 * Air.Bar, ControlReservoirLimit = RunningLimit };

        /// <summary>
        /// The first stage's cylinder pressure, gauge Pa: the brake comes on
        /// at least this far at once, quickly, to take up the rigging (Pugi
        /// et al.: faster filling under 1.6 bar absolute; the figure is
        /// inferred).
        /// </summary>
        public double FirstStageCylinder { get; set; } = 0.6 * Air.Bar;

        /// <summary>The share of loaded cylinder pressure the empty setting gives (inferred: about 1.6 of 3.8 bar).</summary>
        public double EmptyRatio { get; set; } = 0.42;

        /// <summary>The first stage's port from the auxiliary reservoir to the cylinder.</summary>
        public Orifice FirstStage { get; set; } = new Orifice(4.0);

        /// <summary>The application choke in Goods (set to UIC 543's 18–30 s).</summary>
        public Orifice ApplyGoods { get; set; } = new Orifice(1.73);

        /// <summary>The application choke in Passenger (set to UIC 543's 3–5 s).</summary>
        public Orifice ApplyPassenger { get; set; } = new Orifice(4.4);

        /// <summary>The release choke in Goods (set to UIC 543's 45–60 s).</summary>
        public Orifice ReleaseGoods { get; set; } = new Orifice(1.75);

        /// <summary>The release choke in Passenger (set to UIC 543's 15–20 s).</summary>
        public Orifice ReleasePassenger { get; set; } = new Orifice(3.0);

        /// <summary>The quick-service port from the pipe into its chamber.</summary>
        public Orifice QuickService { get; set; } = new Orifice(4.0);

        /// <summary>The auxiliary reservoir's charging choke behind its check valve.</summary>
        public Orifice AuxiliaryCharging { get; set; } = new Orifice(4.0);   // PSR: Kompromiss – füllt deutlich schneller als UIC (~2 mm), zieht die Leitung aber nicht zusammen

        /// <summary>
        /// The wider charging path once the pipe stands this far over the
        /// auxiliary reservoir, Pa: 0.4 bar (Pugi et al. 2004, the auxiliary
        /// reservoir filling device).
        /// </summary>
        public double FastChargingDifference { get; set; } = 0.4 * Air.Bar;

        /// <summary>The fast charging path's choke.</summary>
        public Orifice AuxiliaryFastCharging { get; set; } = new Orifice(4.0);

        /// <summary>The isolated car's cylinder vent.</summary>
        public Orifice IsolatedVent { get; set; } = new Orifice(2.0);

        /// <summary>
        /// The release valve's vent, which empties the control reservoir on a
        /// pull, and the auxiliary reservoir too while held (inferred). A car
        /// standing fully applied off air lets go about 6 s after a pull, then
        /// its cylinder exhausts at its G or P release time. Held, the
        /// auxiliary reservoir drains in about 50 s.
        /// </summary>
        public Orifice ReleaseValve { get; set; } = new Orifice(6.0);
    }

    /// <summary>
    /// A UIC car's three-pressure distributor with its reservoirs and brake
    /// cylinder. It compares the brake pipe with the control reservoir,
    /// which holds the pipe's charged pressure as its memory, and sets the
    /// cylinder by how far the pipe has fallen under it. So the brake
    /// applies and releases in steps (graduated release).
    ///
    /// The auxiliary reservoir charges from the pipe through a check valve,
    /// whenever the pipe stands above it: the pipe can fall while every
    /// reservoir stays full, the reservoirs never feed the pipe, and
    /// repeated applications can't use the brake up. Released, the control
    /// reservoir follows the pipe through a fine choke, so a slow leak
    /// doesn't apply the brake. A low-pressure overcharge (a filling stroke)
    /// overcharges it too, up to its limiter, and brakes then drag unless
    /// the overcharge is let down slowly. Applying, the first stage vents a little pipe air
    /// into the quick-service chamber, which carries the drop on to the next
    /// car.
    /// </summary>
    public sealed class UicDistributor : ICarValve
    {
        /// <summary>How far the pipe must rise from its lowest for the valve to count it a release, Pa (inferred).</summary>
        private const double ReleasingMargin = 0.03 * Air.Bar;

        private readonly UicDistributorSpec spec;
        private readonly Restriction controlCharging;

        // The deepest reduction of this application, Pa.
        private double deepestReduction;

        public UicDistributor(UicDistributorSpec spec = null)
        {
            this.spec = spec ?? new UicDistributorSpec();
            ControlReservoir = new Chamber(this.spec.ControlReservoirVolume);
            AuxiliaryReservoir = new Chamber(this.spec.AuxiliaryReservoirVolume);
            Cylinder = new Chamber(this.spec.CylinderVolume);
            QuickServiceChamber = new Chamber(this.spec.QuickServiceVolume);
            controlCharging = Restriction.WithTimeConstant(this.spec.ControlReservoirVolume, this.spec.ControlFollowSeconds);
        }

        public UicDistributorSpec Spec => spec;

        public Chamber ControlReservoir { get; }

 public double ControlReservoirCeiling { get; set; } = double.NaN;

        // The control reservoir's limit now: the distributor's own, or the line's ceiling where that is lower.
        private double ControlLimit =>
            double.IsNaN(ControlReservoirCeiling) ? spec.ControlReservoirLimit : Math.Min(spec.ControlReservoirLimit, ControlReservoirCeiling);

        public Chamber AuxiliaryReservoir { get; }

        public Chamber Cylinder { get; }

        public Chamber QuickServiceChamber { get; }

        /// <summary>The valve's chambers.</summary>
        public IReadOnlyList<Chamber> Chambers => new[] { ControlReservoir, AuxiliaryReservoir, Cylinder, QuickServiceChamber };

        public double FullServiceCylinder => spec.MaximumCylinder;

        /// <summary>Sets the empty setting's full-service cylinder pressure, gauge Pa.</summary>
        public void SetEmptyCylinder(double cylinder) => spec.EmptyRatio = Math.Max(0, Math.Min(1, cylinder / spec.MaximumCylinder));

        public double ChargeFlow { get; private set; }

        /// <summary>Whether the valve stands out of release: the control reservoir sealed and the cylinder set from it.</summary>
        public bool Applied { get; private set; }

        /// <summary>The G/P lever.</summary>
        public BrakingMode Mode { get; set; } = BrakingMode.Goods;

        /// <summary>The empty/loaded lever.</summary>
        public LoadSetting Load { get; set; } = LoadSetting.Loaded;

        /// <summary>Whether the isolating cock has cut the distributor out: the car runs unbraked and the pipe passes through.</summary>
        public bool Isolated { get; set; }

        /// <summary>The air taken from the pipe in the last step, kg/s.</summary>
        public double PipeDraw { get; private set; }

        /// <summary>The air put into the cylinder in the last step, kg/s, for the airflow's sound.</summary>
        public double FillFlow { get; private set; }

        /// <summary>The air let out of the cylinder in the last step, kg/s, for the exhaust's sound.</summary>
        public double ExhaustFlow { get; private set; }

        /// <summary>The cylinder pressure the valve is holding toward, gauge Pa.</summary>
        public double TargetCylinder { get; private set; }

        /// <summary>The deepest reduction of the application in hand, Pa: the first stage holds until the pipe rises from it.</summary>
        public double DeepestReduction => deepestReduction;

        /// <summary>
        /// Sets whether the valve stands applied and its application's deepest
        /// reduction, as saved: a car in the middle of a graduated release
        /// comes back exactly where it was.
        /// </summary>
        public void RestoreLatch(bool applied, double deepest)
        {
            Applied = applied;
            deepestReduction = applied ? Math.Max(0, deepest) : 0;
        }

        /// <summary>
        /// Charges every chamber to <paramref name="pressure"/> Pa, released:
        /// a car found standing charged, or a test's starting point.
        /// </summary>
        public void ChargeTo(double pressure)
        {
            ControlReservoir.Pressure = pressure;
            AuxiliaryReservoir.Pressure = pressure;
            Cylinder.Pressure = Air.Atmosphere;
            QuickServiceChamber.Pressure = Air.Atmosphere;
            Applied = false;
            TargetCylinder = 0;
        }

        /// <summary>
        /// Sets the chambers to pressures read from the game (a save, or the
        /// stock brake's state when this car first came under the model), Pa
        /// absolute. The valve stands applied if the pipe at
        /// <paramref name="pipe"/> Pa is under the control reservoir by its
        /// threshold.
        /// </summary>
        public void Restore(double control, double auxiliary, double cylinder, double pipe)
        {
            ControlReservoir.Pressure = control;
            AuxiliaryReservoir.Pressure = auxiliary;
            Cylinder.Pressure = Math.Max(Air.Atmosphere, cylinder);
            QuickServiceChamber.Pressure = Air.Atmosphere;
            Applied = control - pipe > spec.ApplyThreshold;
            deepestReduction = Applied ? control - pipe : 0;
            TargetCylinder = 0;
        }

        // The release valve, opened by a pull: it vents the control reservoir until the distributor lets go, then closes by itself.
        private bool releaseValveOpen;

        /// <summary>
        /// A short pull on the release valve, as on a UIC distributor's
        /// release device: it vents the control reservoir until the
        /// distributor lets go of the cylinder, then closes by itself. A car
        /// standing off air releases and stays released; its auxiliary
        /// reservoir keeps its air.
        /// </summary>
        public void PullRelease() => releaseValveOpen = true;

        /// <summary>Whether the release valve stands open from a pull, until the distributor lets go.</summary>
        public bool ReleaseValveOpen => releaseValveOpen;

        /// <summary>Restores the release valve, as saved (a review, 2026-10-27: a car saved mid-release stayed applied).</summary>
        public void RestoreReleaseValve(bool open) => releaseValveOpen = open;

        /// <summary>The release valve held open (a long pull): the auxiliary reservoir drains too, taking the car off air.</summary>
        public bool ReleaseHeld { get; set; }

        /// <summary>
        /// PSR: Lösezug am Wagen gezogen. Der Bremszylinder entlüftet NUR über eine kleine 3-mm-Öffnung,
        /// der Vorratsbehälter behält seine Luft. Der Steuerbehälter wird wie beim echten Lösezug
        /// entlüftet (sonst würde das Steuerventil gleich wieder bremsen). Endet, wenn der Zylinder leer ist.
        /// </summary>
        public bool PsrBleed { get; set; }

        private static readonly Orifice PsrBleedOrifice = new Orifice(3.0);
        private bool psrAuxVenting;   // Lösezug: Vorratsbehälter wird gerade bis unter die Leitung entlüftet

        /// <summary>Gibt es für den Lösezug überhaupt etwas zu entlüften (Zylinder, oder Behälter über der Leitung)?</summary>
        public bool NeedsBleed(Chamber pipe)
        {
            var margin = 0.02 * Air.Bar;
            return Cylinder.Pressure > Air.Atmosphere + Math.Max(0, IndependentCylinder) + margin
                || AuxiliaryReservoir.Pressure > pipe.Pressure + margin
                || ControlReservoir.Pressure > pipe.Pressure + margin
                || PsrFaultActive;
        }

        /// <summary>
        /// PSR: ohne speisende Lok (Luftverlust) fließt der Steuerbehälter nicht in die Leitung zurück.
        /// Sonst folgt er der langsam fallenden Leitung (echte Unempfindlichkeit gegen langsames Absinken)
        /// und der Wagen bremst nie. So zählt der Vergleich Leitung ↔ Vorratsbehälter/Steuerbehälter.
        /// </summary>
        public bool PsrHoldControl { get; set; }

        // ---------------- PSR: Bremsstörungen ----------------
        /// <summary>Chance (0..1) auf eine Störung bei jedem Anlegen/Lösen, aus dem Wagenschaden (CarAir setzt sie).</summary>
        public double PsrFaultChance { get; set; }
        /// <summary>Wagennummer fürs Log.</summary>
        public string PsrCarId { get; set; }

        private PhysxSimulationRework.BrakeFaultKind faultKind;
        private double faultApplyFactor = 1;   // gestörtes Anlegen: 0 = gar nicht, 0,2–0,7 = nur zum Teil
        private double faultDeviation = 1;     // abweichender Druck im Vorratsbehälter: 0,5–1,5 (über 1 = überladen)
        private double faultHoldGauge = -1;    // gestörtes Lösen: so viel Zylinderdruck (Pa Überdruck) bleibt; < 0 = beim Lösen festlegen
        private bool faultSlow;                // verzögerte Reaktion: 50 % langsamer (Anlegen UND Lösen)
        private bool faultSelfVent;            // Zylinder entlüftet sich nach dem Anlegen selbst
        private bool selfVentFilled;
        private static readonly Orifice PsrSelfVentLeak = new Orifice(1.5);
        private const double PsrOverchargeRate = 0.05 * Air.Bar;   // Pa/s, so schnell überlädt ein gestörtes Ventil

        /// <summary>Hat dieses Steuerventil gerade eine Störung (für das Overlay)?</summary>
        public bool PsrFaultActive => faultKind != PhysxSimulationRework.BrakeFaultKind.None;

        private void ClearFaults()
        {
            faultKind = PhysxSimulationRework.BrakeFaultKind.None;
            faultApplyFactor = 1;
            faultDeviation = 1;
            faultHoldGauge = -1;
            faultSlow = false;
            faultSelfVent = false;
            selfVentFilled = false;
        }

        /// <summary>
        /// Würfelt eine Störung aus. Beim Anlegen beginnt ein neuer Bremszyklus (alte Störung weg, alle Arten
        /// möglich); sie gilt bis zum nächsten Anlegen, also auch beim folgenden Lösen. Beim Lösen wird nur
        /// gewürfelt, wenn noch keine Störung da ist (dann: nicht lösen oder verzögert).
        /// </summary>
        private void RollFault(bool applying)
        {
            if (applying)
                ClearFaults();
            else if (faultKind != PhysxSimulationRework.BrakeFaultKind.None)
                return;

            var kind = PhysxSimulationRework.BrakeFaults.Roll(PsrFaultChance, applying);
            double logValue = 0;
            switch (kind)
            {
                case PhysxSimulationRework.BrakeFaultKind.Apply:
                    faultApplyFactor = PhysxSimulationRework.BrakeFaults.Rng() < 0.5 ? 0 : 0.2 + 0.5 * PhysxSimulationRework.BrakeFaults.Rng();
                    logValue = faultApplyFactor;
                    break;
                case PhysxSimulationRework.BrakeFaultKind.Release:
                    if (!applying)
                        faultHoldGauge = HoldOnRelease();
                    logValue = faultHoldGauge / Air.Bar;
                    break;
                case PhysxSimulationRework.BrakeFaultKind.Delay:
                    faultSlow = true;
                    break;
                case PhysxSimulationRework.BrakeFaultKind.Pressure:
                {
                    var amount = 0.05 + 0.45 * PhysxSimulationRework.BrakeFaults.Rng();
                    faultDeviation = PhysxSimulationRework.BrakeFaults.Rng() < 0.5 ? 1 - amount : 1 + amount;
                    logValue = faultDeviation;
                    break;
                }
                case PhysxSimulationRework.BrakeFaultKind.SelfVent:
                    faultSelfVent = true;
                    break;
                default:
                    return;
            }

            faultKind = kind;
            PhysxSimulationRework.BrakeFaults.Log(PsrCarId, kind, applying, logValue);
        }

        /// <summary>Gestörtes Lösen: der ganze oder ein Teil (30–90 %) des jetzigen Zylinderdrucks bleibt.</summary>
        private double HoldOnRelease()
        {
            var gauge = Math.Max(0, Cylinder.Pressure - Air.Atmosphere);
            return PhysxSimulationRework.BrakeFaults.Rng() < 0.5 ? gauge : gauge * (0.3 + 0.6 * PhysxSimulationRework.BrakeFaults.Rng());
        }

        /// <summary>
        /// Abweichender Druck: der Vorratsbehälter (und mit ihm der Steuerbehälter) stellt sich auf
        /// Leitungsdruck × Abweichung ein. Überladen (über 1) kann das Steuerventil mit vollem Leitungsdruck
        /// nicht mehr lösen – erst der Lösezug hilft. Unterladen bremst schwächer.
        /// </summary>
        private void ApplyPressureFault(Chamber pipe, double dt)
        {
            if (faultKind != PhysxSimulationRework.BrakeFaultKind.Pressure || pipe.Pressure <= Air.Atmosphere + 0.5 * Air.Bar)
                return;

            var target = Air.Atmosphere + (pipe.Pressure - Air.Atmosphere) * faultDeviation;
            if (faultDeviation > 1)
            {
                var step = PsrOverchargeRate * dt;
                if (AuxiliaryReservoir.Pressure < target)
                    AuxiliaryReservoir.Pressure = Math.Min(target, AuxiliaryReservoir.Pressure + step);
                if (!Applied && ControlReservoir.Pressure < target)
                    ControlReservoir.Pressure = Math.Min(target, ControlReservoir.Pressure + step);
            }
            else if (AuxiliaryReservoir.Pressure > target)
                AuxiliaryReservoir.Pressure = Math.Max(target, AuxiliaryReservoir.Pressure - PsrOverchargeRate * dt);
        }

        /// <inheritdoc/>
        public double IndependentCylinder { get; set; }

        // PSR: Leitungsdruck der letzten 5 s (eine Probe pro Sekunde) für den Beschleuniger
        private readonly double[] pipeHistory = new double[6];
        private int pipeHistoryCount;
        private int pipeHistoryIndex;
        private double pipeHistoryTimer;
        private const double QuickServiceDrop = 0.5 * Air.Bar;

        private void TrackPipe(Chamber pipe, double dt)
        {
            pipeHistoryTimer += dt;
            if (pipeHistoryCount > 0 && pipeHistoryTimer < 1.0)
                return;
            pipeHistoryTimer = 0;
            pipeHistory[pipeHistoryIndex] = pipe.Pressure;
            pipeHistoryIndex = (pipeHistoryIndex + 1) % pipeHistory.Length;
            if (pipeHistoryCount < pipeHistory.Length) pipeHistoryCount++;
        }

        private bool PipeFallingFast(Chamber pipe)
        {
            double max = pipe.Pressure;
            for (int i = 0; i < pipeHistoryCount; i++)
                if (pipeHistory[i] > max) max = pipeHistory[i];
            return max - pipe.Pressure > QuickServiceDrop;
        }

        /// <summary>Advances the valve <paramref name="dt"/> s against its car's section of <paramref name="pipe"/>.</summary>
        public void Step(Chamber pipe, double dt)
        {
            TrackPipe(pipe, dt);
            var pipeBefore = pipe.Mass;
            var exhausted = 0.0;
            FillFlow = 0;
            ChargeFlow = 0;
            if (Isolated)
            {
                Applied = false;
                // Released, the release valve closes by itself: a pull on a cut-out car isn't kept for when it's cut in.
                releaseValveOpen = false;
                TargetCylinder = 0;
                exhausted += spec.IsolatedVent.Vent(Cylinder, dt);
                exhausted += spec.IsolatedVent.Vent(QuickServiceChamber, dt);
                PipeDraw = 0;
                ExhaustFlow = exhausted / dt;
                return;
            }

            // PSR: Lösezug gezogen → Vorratsbehälter (und Steuerbehälter) nur bis knapp unter die Leitung
            // entlüften (Leitung leer → ganz leer), damit das Steuerventil danach nicht wieder anlegt.
            var psrAuxTarget = Math.Max(Air.Atmosphere, pipe.Pressure - 0.05 * Air.Bar);
            if (PsrBleed)
            {
                // nur wenn der Behälter wirklich ÜBER der Leitung liegt – liegt er gleich auf, wird nichts entlüftet (kein Zischen)
                var overPipe = pipe.Pressure + 0.02 * Air.Bar;
                if (AuxiliaryReservoir.Pressure > overPipe || (psrAuxVenting && AuxiliaryReservoir.Pressure > psrAuxTarget))
                {
                    psrAuxVenting = true;
                    exhausted += spec.ReleaseValve.Vent(AuxiliaryReservoir, dt, psrAuxTarget);
                }
                if (ControlReservoir.Pressure > overPipe || (psrAuxVenting && ControlReservoir.Pressure > psrAuxTarget))
                    exhausted += spec.ReleaseValve.Vent(ControlReservoir, dt, psrAuxTarget);
                ClearFaults();   // der Lösezug hilft gegen klemmendes / überladenes Steuerventil
            }
            else
            {
                // unterladen (Störung): nicht über den gestörten Zielwert nachfüllen
                var underTarget = faultKind == PhysxSimulationRework.BrakeFaultKind.Pressure && faultDeviation < 1
                    ? Air.Atmosphere + (pipe.Pressure - Air.Atmosphere) * faultDeviation : double.MaxValue;
                if (AuxiliaryReservoir.Pressure < underTarget)
                    ChargeAuxiliary(pipe, dt);
                ApplyPressureFault(pipe, dt);
            }

            if (releaseValveOpen || ReleaseHeld)
            {
                exhausted += spec.ReleaseValve.Vent(ControlReservoir, dt);
                if (ReleaseHeld)
                    exhausted += spec.ReleaseValve.Vent(AuxiliaryReservoir, dt);
            }

            var reduction = ControlReservoir.Pressure - pipe.Pressure;
            if (!Applied && reduction > spec.ApplyThreshold)
            {
                Applied = true;
                deepestReduction = 0;
                if (!PsrBleed) RollFault(true);
            }
            else if (Applied && reduction < spec.ReleaseThreshold)
            {
                Applied = false;
                if (!PsrBleed) RollFault(false);
            }
            // Released, the release valve closes by itself.
            if (!Applied)
                releaseValveOpen = false;

            if (Applied)
            {
                // PSR: Beschleuniger (Quick Service) nur bei einer echten Bremsung von der Lok: Leitung fällt um
                // mehr als 0,5 bar innerhalb von 5 s. Langsamer Druckverlust oder ein einzelner Wagen, der wegen
                // einer Abweichung anlegt, reißen die anderen nicht mehr mit.
                if (PipeFallingFast(pipe))
                    spec.QuickService.PassOneWay(pipe, QuickServiceChamber, dt);
                deepestReduction = Math.Max(deepestReduction, reduction);
                var target = spec.MaximumCylinder * reduction / spec.FullServiceReduction;
                var emergency = !double.IsNaN(spec.EmergencyCylinder) && reduction > spec.EmergencyReduction;
                // The first stage holds its minimum application until the driver starts to release.
                if (reduction > deepestReduction - ReleasingMargin)
                    target = Math.Max(target, spec.FirstStageCylinder);
                target = emergency ? spec.EmergencyCylinder : Math.Min(target, spec.MaximumCylinder);
                if (Load == LoadSetting.Empty)
                    target *= spec.EmptyRatio;
                // Another mod's independent on the car holds it at no less (ICarValve.IndependentCylinder).
                target = Math.Max(target, Math.Max(0, IndependentCylinder));
                // PSR-Störung: nur zum Teil / gar nicht angelegt, abweichender Druck
                target *= faultApplyFactor;
                target = Math.Max(target, Math.Max(0, IndependentCylinder));
                TargetCylinder = target;
                if (PsrBleed)
                    exhausted += PsrBleedOrifice.Vent(Cylinder, dt, Air.Atmosphere);
                else if (faultSelfVent && selfVentFilled)
                {
                    // dauerentlüftend: nach dem Anlegen kein Nachfüllen mehr, der Zylinder bläst selbst ab
                    exhausted += PsrSelfVentLeak.Vent(Cylinder, dt);
                }
                else
                {
                    exhausted += SetCylinder(Air.Atmosphere + target, faultSlow ? dt * 0.5 : dt);
                    if (faultSelfVent && Cylinder.Pressure >= Air.Atmosphere + target - 0.02 * Air.Bar)
                        selfVentFilled = true;
                }
            }
            else
            {
                var ceiling = Air.Atmosphere + ControlLimit;
                if (PsrHoldControl)
                {
                    if (pipe.Pressure > ControlReservoir.Pressure)
                        ChargeFlow += Math.Max(0, controlCharging.Pass(pipe, ControlReservoir, dt, ceiling)) / dt;
                }
                else
                    ChargeFlow += Math.Max(0, controlCharging.Pass(pipe, ControlReservoir, dt, ceiling)) / dt;
                // Held over the ceiling (charged behind a valve that holds the pipe higher), it comes down to it through the
                // same choke while released, so a lower running pressure later doesn't apply the car.
                if (ControlReservoir.Pressure > ceiling)
                {
                    var relieved = Math.Min(controlCharging.Conductance * (ControlReservoir.Pressure - ceiling) * dt, -ControlReservoir.MassToReach(ceiling));
                    ControlReservoir.Mass -= relieved;
                    exhausted += relieved;
                }
                // Released, the cylinder lets go, down to another mod's independent on the car, filled from the auxiliary.
                // PSR-Störung: Steuerventil löst nicht / nur zum Teil
                if (faultKind == PhysxSimulationRework.BrakeFaultKind.Release && faultHoldGauge < 0)
                    faultHoldGauge = HoldOnRelease();   // beim Anlegen ausgewürfelt, wirkt jetzt beim Lösen
                var hold = faultKind == PhysxSimulationRework.BrakeFaultKind.Release ? Math.Max(0, faultHoldGauge) : 0;
                TargetCylinder = Math.Max(Math.Max(0, IndependentCylinder), hold);
                if (PsrBleed)
                {
                    var floor = Air.Atmosphere + Math.Max(0, IndependentCylinder);
                    exhausted += PsrBleedOrifice.Vent(Cylinder, dt, floor);
                    if (Cylinder.Pressure <= floor + 0.01 * Air.Bar && (!psrAuxVenting || AuxiliaryReservoir.Pressure <= psrAuxTarget + 0.01 * Air.Bar))
                    {
                        PsrBleed = false;
                        psrAuxVenting = false;
                    }
                }
                else if (hold > 0 && Cylinder.Pressure < Air.Atmosphere + hold)
                {
                    // klemmt: weder nachfüllen noch entlüften
                }
                else
                    exhausted += SetCylinder(Air.Atmosphere + TargetCylinder, faultSlow ? dt * 0.5 : dt);
                exhausted += spec.QuickService.Vent(QuickServiceChamber, dt);
            }

            PipeDraw = (pipeBefore - pipe.Mass) / dt;
            ExhaustFlow = exhausted / dt;
        }

        private void ChargeAuxiliary(Chamber pipe, double dt)
        {
            var choke = pipe.Pressure - AuxiliaryReservoir.Pressure > spec.FastChargingDifference
                ? spec.AuxiliaryFastCharging
                : spec.AuxiliaryCharging;
            ChargeFlow = choke.PassOneWay(pipe, AuxiliaryReservoir, dt) / dt;
        }

        /// <summary>Fills or vents the cylinder toward <paramref name="target"/> Pa. Returns the air vented, kg.</summary>
        private double SetCylinder(double target, double dt)
        {
            var cylinder = Cylinder.Pressure;
            if (cylinder < target)
            {
                var firstStage = cylinder < Air.Atmosphere + spec.FirstStageCylinder;
                var choke = firstStage ? spec.FirstStage : Mode == BrakingMode.Goods ? spec.ApplyGoods : spec.ApplyPassenger;
                FillFlow += choke.PassOneWay(AuxiliaryReservoir, Cylinder, dt, target) / dt;
                return 0;
            }
            if (cylinder > target)
            {
                var choke = Mode == BrakingMode.Goods ? spec.ReleaseGoods : spec.ReleasePassenger;
                return choke.Vent(Cylinder, dt, target);
            }
            return 0;
        }
    }
}
