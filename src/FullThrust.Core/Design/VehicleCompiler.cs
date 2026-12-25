using FullThrust.Core.Rendering;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Design;

// A design made real: the vehicle to fly, and what stands in the way of flying it.
public sealed record CompiledVehicle(VehicleData Data, IReadOnlyList<string> Problems);

// Puts a vehicle together from its design and its mission.
public static class VehicleCompiler {

    // Metres between a side booster and the hull it is strapped to, by the booster's own width.
    private const double SideGap = 0.12;

    // Metres a nozzle keeps from the dome under it.
    private const double Gap = 0.8;

    // Of an adapter between hulls of different width: its length by the difference, and kilograms by square metre.
    private const double AdapterSlope = 0.8;
    private const double AdapterMass = 32;

    // Of a nose over a side booster that comes without one, by its width.
    private const double NoseLength = 1.35;

    // The fairing model's own size, and what the real one weighs.
    private const double FairingDiameter = 5.33;
    private const double FairingLength = 13.08;
    private const double LongFairingLength = 16.45;
    private const double FairingMass = 1900;

    // Of the adapter the payload stands on.
    private const double SeatHeight = 0.95;
    private const double SeatMass = 90;

    public static CompiledVehicle Compile(VehicleDesign design, MissionDesign mission, DesignLibrary library, MissionTuning? tuning = null) {

        var problems = new List<string>();
        var site = library.Site(mission.Site);

        var data = new VehicleData {

            Id = design.Id,
            Name = design.Name,
            Manufacturer = design.Manufacturer,
            Description = design.Description,
            Sources = design.Sources,
            Pad = new PadData { YawDeg = site.YawDeg },
            Site = site.Site,

        };

        AddStages(data, design, library, problems);

        if (design.Cargo is { } cargo) {

            AddCargo(data.Stages[^1], cargo, library, problems);

        }

        data.Propellants = [.. library.Propellants.Where(p => data.Stages.Exists(s => s.Tanks.Exists(t => t.Propellant == p.Name)))];
        new MissionCompiler(design, mission, library, tuning ?? new MissionTuning(), data, problems).Run();

        return new CompiledVehicle(data, problems);

    }

    // Id of the side booster with an ordinal, from 1.
    public static string SideId(int ordinal) => $"side-{ordinal}";

    public static EngineData Engine(VehicleDesign design, DesignLibrary library, string id) => design.Engines.Find(e => e.Id == id) is { } own ? EngineSolver.Build(own, library) : library.Engine(id).Data;

    private static void AddStages(VehicleData data, VehicleDesign design, DesignLibrary library, List<string> problems) {

        var sides = design.Side is { Count: > 0 } ? design.Side : null;
        var choices = design.Stages.Concat(sides is null ? [] : [sides.Stage]).ToList();
        var engines = choices.SelectMany(s => s.Engines.Select(e => e.Engine)).Distinct().ToDictionary(id => id, id => Engine(design, library, id));

        // From the top down, as each stage has to make room for the nozzles above it.
        var stages = new List<StageData>();
        var above = (StageData?)null;

        for (var i = design.Stages.Count - 1; i >= 0; i--) {

            var stage = StageBuilder.Build(design.Stages[i], library.Kit(design.Stages[i].Kit), library, engines, above is null ? 0 : Hang(above, engines), problems);

            if (above is not null) {

                var kit = library.Kit(design.Stages[i].Kit);

                if (kit.Capped) {

                    problems.Add($"{stage.Name} ends in a nose; nothing can stand on it.");

                }

                Adapt(stage, above.Diameter, kit.Finish);

            }

            stages.Insert(0, stage);
            above = stage;

        }

        var height = 0.0;

        foreach (var stage in stages) {

            stage.Base = height;
            height += stage.Length;

        }

        if (sides is not null) {

            data.Stages.AddRange(Sides(sides, stages[0], library, engines, problems));

        }

        CheckEngines(design, stages[0], sides?.Stage, library, engines, problems);

        data.Stages.AddRange(stages);
        data.Engines = [.. data.Stages.SelectMany(s => s.Engines.Select(e => e.Engine)).Distinct().Select(id => engines[id])];

    }

    // Engines that light on the pad have to run in thick air, and pumps have only so much to give.
    private static void CheckEngines(VehicleDesign design, StageData first, StageDesign? side, DesignLibrary library, Dictionary<string, EngineData> engines, List<string> problems) {

        foreach (var id in first.Engines.Select(e => e.Engine).Concat(side?.Engines.Where(e => e.Count > 0).Select(e => e.Engine) ?? []).Distinct()) {

            if (new EngineDefinition(engines[id]).SeparationPressure < EngineDefinition.SeaLevelPressure) {

                problems.Add($"{engines[id].Name}'s nozzle is too wide to run at sea level.");

            }

        }

        foreach (var own in design.Engines.Where(e => engines.ContainsKey(e.Id))) {

            var cycle = library.Cycle(own.Cycle);

            if (cycle.MaxThrust > 0 && engines[own.Id].ThrustVacuum > cycle.MaxThrust) {

                problems.Add($"{own.Name} is too big for its pumps: {cycle.Name.ToLowerInvariant()} engines stop at {cycle.MaxThrust / 1000:F0} kN.");

            }

        }

    }

    // Metres a stage's nozzles reach down below its base, with some to spare; 0 when they do not.
    private static double Hang(StageData stage, Dictionary<string, EngineData> engines) {

        var lowest = stage.Engines.Count == 0 ? 0 : stage.Engines.Min(m => m.Y - engines[m.Engine].Length);

        return lowest < -0.01 ? Gap - lowest : 0;

    }

    // A cone from one hull's width to the next, carried by the lower stage.
    private static void Adapt(StageData stage, double diameter, string finish) {

        if (Math.Abs(stage.Diameter - diameter) < 0.02) {

            return;

        }

        var length = Math.Abs(stage.Diameter - diameter) * AdapterSlope;

        if (stage.Model is { } model) {

            stage.Hull = [new HullPieceData { Model = model }];
            stage.Model = null;

        }

        stage.Hull.Add(new HullPieceData { Shape = "adapter", Finish = finish, Y = stage.Length, Foot = stage.Diameter, Head = diameter, Length = length });
        stage.Length += length;
        stage.DryMass += Math.PI * (stage.Diameter + diameter) / 2 * length * AdapterMass;

    }

    private static IEnumerable<StageData> Sides(SideDesign sides, StageData core, DesignLibrary library, Dictionary<string, EngineData> engines, List<string> problems) {

        var kit = library.Kit(sides.Stage.Kit);
        var stage = StageBuilder.Build(sides.Stage, kit, library, engines, 0, problems);

        if (!kit.Capped) {

            var length = stage.Diameter * NoseLength;

            stage.Hull = stage.Model is { } model ? [new HullPieceData { Model = model }] : stage.Hull;
            stage.Model = null;
            stage.Hull.Add(new HullPieceData { Shape = "nose", Finish = kit.Finish, Y = stage.Length, Foot = stage.Diameter, Length = length });
            stage.Length += length;
            stage.NoseLength = length;
            stage.NoseFineness = 0.7;

        }

        var radius = (core.Diameter + stage.Diameter) / 2 + stage.Diameter * SideGap;

        if (radius * 2 * Math.Sin(Math.PI / Math.Max(sides.Count, 2)) < stage.Diameter * 1.02) {

            problems.Add($"{sides.Count} side boosters do not fit round the first stage.");

        }

        for (var i = 0; i < sides.Count; i++) {

            var one = StageBuilder.Copy(stage);
            var place = VehicleDefinition.OnRing(radius, Math.Tau * i / sides.Count, 0);

            one.Id = SideId(i + 1);
            one.Name = $"{stage.Name} {(char)('A' + i)}";
            one.Axis = [place.X, place.Z];

            yield return one;

        }

    }

    // The payload on its adapter, and the fairing round both.
    private static void AddCargo(StageData top, CargoDesign cargo, DesignLibrary library, List<string> problems) {

        var payload = cargo.Payload.Length > 0 ? library.Payload(cargo.Payload) : null;
        var inside = top.NoseLength > 0;
        var wide = cargo.FairingDiameter;
        var length = cargo.Fairing switch { "standard" => FairingLength, "long" => LongFairingLength, _ => 0 } * wide / FairingDiameter;

        // A ship with a nose of its own keeps its load behind it.
        var seat = inside ? top.Length - top.NoseLength * 1.15 : top.Length + SeatHeight * top.Diameter / 3.66;

        if (payload is not null) {

            var room = inside ? top.NoseLength * 0.6 : length > 0 ? length * 0.55 : payload.Height * 3;
            var size = Math.Min(Math.Cbrt(cargo.Mass / payload.Mass), Math.Min(room / payload.Height, (inside || length <= 0 ? top.Diameter : wide) * 0.8 / payload.Width));

            if (!inside) {

                var seatSize = top.Diameter / 3.66;

                top.Parts.Add(new PartData { Id = "payload-seat", Model = ModelList.PayloadSeat, Y = top.Length, Scale = seatSize });
                top.DryMass += SeatMass * seatSize * seatSize;

            }

            top.Parts.Add(new PartData {

                Id = "payload",
                Name = payload.Name,
                Model = payload.Model,
                Shape = payload.Model is null ? new HullPieceData { Shape = "barrel", Foot = payload.Width * size, Length = payload.Height * size } : null,
                PhaseDeg = inside ? 180 : 0,
                Y = seat,
                Scale = size,
                Mass = cargo.Mass,
                CenterOfMass = [0, payload.Height * size / 2, 0],
                Jettison = "payload",
                Payload = true,

                // Out through the door on the lee side, or up off the adapter.
                Push = inside ? [1.5, 0, 0] : [0, 0.6, 0],
                Body = inside ? null : new BodyData { Length = payload.Height * size, Diameter = payload.Width * size },

            });

        }

        if (length <= 0 || inside) {

            return;

        }

        if (wide < top.Diameter) {

            problems.Add("The fairing is narrower than the stage it stands on.");

        }

        var scale = wide / FairingDiameter;

        top.Parts.Add(new PartData {

            Id = "fairing",
            Name = "Fairing half",
            Model = cargo.Fairing == "long" ? ModelList.LongFairing : ModelList.Fairing,
            Count = 2,
            Y = top.Length,
            Scale = scale,
            Mass = FairingMass / 2 * scale * scale * length / (FairingLength * scale),
            CenterOfMass = [1.35 * scale, length * 0.42, 0],
            Jettison = "fairing",
            Push = [3.5, 0, 0],
            SpinDeg = [0, 0, -9],
            Body = new BodyData { Length = length, Diameter = wide, NoseLength = length * 0.45, NoseFineness = 0.65 },

        });

    }

}
