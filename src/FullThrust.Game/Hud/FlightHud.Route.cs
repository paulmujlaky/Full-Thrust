using Brutal.Numerics;
using FullThrust.Core.Bodies;
using FullThrust.Core.Flight;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// The whole flight as one drawing: only the legs its plan has, and every vehicle where it is along them.
public sealed partial class FlightHud {

    // Curves about the middle of the screen: up, a stage back to where it came from and down there, one that goes on and down, the last one round and down.
    private static readonly float2[][] Route = [.. new float[][] {

        [300, 850, 330, 800, 440, 775, 540, 765],
        [540, 765, 630, 750, 610, 728, 520, 738],
        [520, 738, 420, 750, 335, 790, 318, 850],
        [540, 765, 660, 742, 760, 770, 790, 850],
        [540, 765, 640, 742, 760, 728, 1080, 728],
        [1080, 728, 1200, 728, 1285, 770, 1300, 850],

    }.Select(leg => Enumerable.Range(0, 4).Select(i => new float2((leg[i * 2] - 300) * 0.32f - 160, 782 + (leg[i * 2 + 1] - 728) * 0.42f)).ToArray())];

    private const int Up = 0;
    private const int Back = 1;
    private const int Down = 2;
    private const int Ahead = 3;
    private const int Round = 4;
    private const int Home = 5;

    private const int RouteSteps = 24;

    // Of the way round, what the burn to orbit takes up.
    private const double InsertionShare = 0.4;

    // Of the way ahead of the pad, what a capsule is still rising on.
    private const double RiseShare = 0.2;

    // Metres over the ground at which something falling back has a drawn leg's height left.
    private const double FallHeight = 160_000;

    // Metres of height that an orbit cannot do without.
    private const double LowestOrbit = 100_000;

    private readonly float2[] _leg = new float2[RouteSteps + 1];

    // When each vessel began on the leg it is on.
    private readonly Dictionary<int, (int Leg, double Start)> _since = [];

    private readonly bool[] _legs = new bool[6];

    private VehicleDefinition? _planned;

    // Which legs a vehicle's plan has.
    private void Plan(VehicleDefinition vehicle) {

        if (_planned == vehicle) {

            return;

        }

        _planned = vehicle;
        _since.Clear();
        Array.Clear(_legs);
        _legs[Up] = true;
        _lunar = vehicle.Data.Lunar;

        foreach (var phase in vehicle.Data.Phases) {

            _legs[Back] |= TurnsBack(phase);
            _legs[Down] |= TurnsBack(phase);
            _legs[Ahead] |= phase.Program == "landing" && StageOf(vehicle, phase) is { } stage && !Returns(vehicle, stage) && !Flies(vehicle, stage, "insertion");
            _legs[Ahead] |= phase.Program == "parachute" && !_lunar;
            _legs[Round] |= phase.Program == "insertion";
            _legs[Home] |= !_lunar && (phase.Program == "entry" || phase.Program == "transfer" && phase.Get("perigee", 0) < LowestOrbit || phase.Program == "insertion" && phase.Get("other", LowestOrbit) < LowestOrbit);

        }

    }

    private static StageData? StageOf(VehicleDefinition vehicle, PhaseData phase) => vehicle.Data.Stages.Find(s => phase.Id.StartsWith(s.Id + "-", StringComparison.Ordinal));

    private static bool Flies(VehicleDefinition vehicle, StageData stage, string program) => vehicle.Data.Phases.Exists(p => p.Program == program && StageOf(vehicle, p) == stage);

    // Rather than only falling short, to a pad further on.
    private static bool TurnsBack(PhaseData phase) => phase.Program == "boostback" && phase.Get("onwards", 0) <= 0;

    private static bool Returns(VehicleDefinition vehicle, StageData stage) => vehicle.Data.Phases.Exists(p => TurnsBack(p) && StageOf(vehicle, p) == stage);

    private void DrawRoute(Vessel vessel) {

        Plan(vessel.Vehicle);

        for (var leg = 0; leg < Route.Length; leg++) {

            if (_legs[leg]) {

                Leg(leg, 1, UiColor.White.Fade(0.3));

            }

        }

        for (var i = 0; i < _session.Simulation.Vessels.Count; i++) {

            var other = _session.Simulation.Vessels[i];

            if (other.IsDebris || other.Fate == VesselFate.Lost) {

                continue;

            }

            var (leg, share) = Progress(other);

            if (leg != Up) {

                Leg(Up, 1, UiColor.White);

            }

            if (leg is Down or Home) {

                Leg(leg - 1, 1, UiColor.White);

            }

            Leg(leg, share, UiColor.White);

            var place = UiPath.Curve(Route[leg][0], Route[leg][1], Route[leg][2], Route[leg][3], (float)share);

            _ui.Circle(Middle + place.X, place.Y, other == vessel ? 5 : 3.2, UiColor.White);

        }

    }

    private void Leg(int leg, double share, UiColor color) {

        for (var i = 0; i <= RouteSteps; i++) {

            _leg[i] = UiPath.Curve(Route[leg][0], Route[leg][1], Route[leg][2], Route[leg][3], (float)(share * i / RouteSteps)) + new float2((float)Middle, 0);

        }

        _ui.Polyline(_leg, 1.4, color);

    }

    private (int Leg, double Share) Progress(Vessel vessel) {

        var guide = vessel.Guide;
        var height = vessel.Environment.GroundAltitude;

        // Left to itself it stays up or falls.
        if (vessel.Spent && vessel.Fate == VesselFate.Flying) {

            return InOrbit(vessel) ? (Round, 1) : (vessel.HighestStage == vessel.Vehicle.Stages.Length - 1 && _legs[Round] ? Home : Ahead, 0.95 * Math.Clamp(1 - height / FallHeight, 0, 1));

        }

        switch (vessel.Phase?.Program) {

            case "hold":

                return (Up, 0);

            case "ascent":

                return (Up, Math.Clamp(height / 70_000, 0, 1));

            case "parachute" when vessel.Fate == VesselFate.Flying:

                // Up over the top first, then by the height it has lost.
                return (Ahead, double3.Dot(vessel.Environment.AirVelocity, vessel.Environment.Gravity) < 0 ? RiseShare * Math.Clamp(height / FallHeight, 0, 1) : RiseShare + (0.96 - RiseShare) * (1 - Math.Clamp(height / Math.Max(vessel.Peak, 1), 0, 1)));

            case "boostback" when TurnsBack(vessel.Phase):

                return (Back, guide.Goal > 0 ? Math.Clamp(1 - guide.ToGo / guide.Goal, 0, 1) : 0);

            case "insertion":

                return (Round, Math.Clamp((vessel.Environment.AirSpeed - 1200) / 6200, 0, 1) * InsertionShare);

            case "orbit" or "coast" or "transfer":

                return (Round, InsertionShare + (1 - InsertionShare) * Orbited(vessel));

            case "deorbit":

                return (Round, 1);

        }

        var leg = vessel.Phase?.Program == "entry" || vessel.LowestStage == vessel.Vehicle.Stages.Length - 1 && _legs[Round] ? Home : Returns(vessel.Vehicle, vessel.Vehicle.Stages[Math.Max(vessel.LowestStage, 0)].Data) ? Down : Ahead;

        if (vessel.Fate != VesselFate.Flying) {

            return (leg, 1);

        }

        if (vessel.Phase?.Program == "landing") {

            return (leg, 0.98);

        }

        // A fall has several phases with burns between them, all of them one leg.
        if (!_since.TryGetValue(vessel.Id, out var since) || since.Leg != leg || since.Start > _time) {

            _since[vessel.Id] = since = (leg, _time);

        }

        return (leg, guide.HasImpact && guide.ImpactTime > since.Start ? Math.Clamp((_time - since.Start) / (guide.ImpactTime - since.Start), 0, 1) * 0.96 : 0);

    }

    // Share of what is to be done in orbit that is behind it, with every step as long as the next.
    private double Orbited(Vessel vessel) {

        var vehicle = vessel.Vehicle;
        var guide = vessel.Guide;
        var phases = vehicle.Data.Phases;
        var first = phases.FindIndex(p => p.Program == "insertion");
        var before = 0;
        var all = 0;

        for (var at = first >= 0 ? vehicle.PhaseIndex(phases[first].Next) : guide.Phase; at >= 0 && all < phases.Count && phases[at].Program is "orbit" or "coast" or "transfer"; at = vehicle.PhaseIndex(phases[at].Next)) {

            before = at == guide.Phase ? all : before;
            all++;

        }

        var along = guide.EventTime > guide.PhaseStart ? Math.Clamp((_time - guide.PhaseStart) / (guide.EventTime - guide.PhaseStart), 0, 1) : 0;

        return (before + along) / Math.Max(all, 1);

    }

    private bool InOrbit(Vessel vessel) => _session.Simulation.Orbit(vessel) is { IsClosed: true } orbit && orbit.Periapsis > _system[vessel.Environment.Body].Radius + LowestOrbit;

}
