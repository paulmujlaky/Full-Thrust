using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Design;

// A design made real: the vehicle to fly, and what stands in the way of flying it.
public sealed record CompiledVehicle(VehicleData Data, IReadOnlyList<string> Problems);

// Puts a vehicle together from its design and its mission.
public static class VehicleCompiler {

    // Metres between a side booster and the hull it is strapped to, by the booster's own width.
    private const double SideGap = 0.12;

    // Metres that a kit's own place beside its core may be off that.
    private const double RingSlack = 0.5;

    // Metres a nozzle keeps from the dome under it.
    private const double Gap = 0.8;

    // Of an adapter between hulls of different width: its length by the difference, and kilograms by square metre.
    private const double AdapterSlope = 0.8;
    private const double AdapterMass = 32;

    // Of a nose over a side booster that comes without one, by its width.
    private const double NoseLength = 1.35;

    // How far a fairing half's middle lies from the axis, by its width.
    private const double ShellMiddle = 0.2533;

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

        if (library.Kit(design.Stages[^1]).Bay is { } bay) {

            BayLoader.Load(data.Stages[^1], library.Kit(design.Stages[^1]), bay, design.Cargo, mission, library, problems);

        } else if (design.Cargo is { } cargo) {

            AddCargo(data.Stages[^1], library.Kit(design.Stages[^1]), cargo, library, problems);

        }

        foreach (var stage in data.Stages) {

            Dress(stage, library.Kits.Find(k => k.Id + ".json" == stage.Outline), mission);

        }

        if (mission.Station.Length > 0) {

            var kit = library.Kit(mission.Station);
            var station = StageBuilder.Copy(kit.Stage);

            station.Outline = kit.Id + ".json";
            station.Abroad = mission.Orbit ?? new StationData();
            station.Dock = mission.Port.Length > 0 ? kit.Ports[mission.Port] : station.Dock;
            data.Stages.Add(station);

        }

        data.Propellants = [.. library.Propellants.Where(p => data.Stages.Exists(s => s.Tanks.Exists(t => t.Propellant == p.Name)))];
        data.Start = tuning?.Start ?? (site.Start > 0 ? site.Start : null);

        new MissionCompiler(design, mission, library, tuning ?? new MissionTuning(), data, problems).Run();

        return new CompiledVehicle(data, problems);

    }

    // Gives a stage the name and paint of one craft of its kit.
    private static void Dress(StageData stage, KitData? kit, MissionDesign mission) {

        stage.Parts.RemoveAll(p => mission.Without.Exists(w => p.Id == w || p.Id.StartsWith(w + "-")));

        if (kit?.Variants.Find(v => v.Id == mission.Craft) is not { } variant) {

            return;

        }

        stage.Name = variant.Name.Length > 0 ? variant.Name : stage.Name;
        stage.DryMass = variant.DryMass > 0 ? variant.DryMass : stage.DryMass;
        stage.Model = stage.Model is { } model ? variant.Models.GetValueOrDefault(model, model) : null;

        foreach (var piece in stage.Hull) {

            piece.Model = piece.Model is { } own ? variant.Models.GetValueOrDefault(own, own) : null;

        }

        foreach (var part in stage.Parts) {

            part.Model = part.Model is { } own ? variant.Models.GetValueOrDefault(own, own) : null;

        }

    }

    // Id of the side booster with an ordinal, from 1.
    public static string SideId(int ordinal) => $"side-{ordinal}";

    // The vehicle as it stands, without a mission to fly: for looking at and weighing while it is being built.
    public static CompiledVehicle Assemble(VehicleDesign design, DesignLibrary library) {

        var problems = new List<string>();
        var data = new VehicleData { Id = design.Id, Name = design.Name };

        AddStages(data, design, library, problems);

        if (design.Cargo is { } cargo) {

            AddCargo(data.Stages[^1], library.Kit(design.Stages[^1]), cargo, library, problems);

        }

        data.Propellants = [.. library.Propellants.Where(p => data.Stages.Exists(s => s.Tanks.Exists(t => t.Propellant == p.Name)))];

        return new CompiledVehicle(data, problems);

    }

    // Metres off the core's axis that boosters at its side stand at.
    public static double Ring(KitData kit, double core, double side) {

        var close = (core + side) / 2 + side * SideGap;

        // Where its own rocket has it, unless this core is of another size.
        return kit.Ring > 0 && Math.Abs(kit.Ring - close) < RingSlack ? kit.Ring : close;

    }

    // Degrees round the core that each of so many usually stands at.
    public static double[] Turns(KitData kit, int count) => kit.Spread.TryGetValue(count, out var spread) ? spread : [.. Enumerable.Range(0, count).Select(i => kit.PhaseDeg + 360.0 * i / count)];

    // Metres of a stage without the cone to the next.
    public static double Trunk(StageData stage) => stage.Length - stage.Hull.Where(p => p.Shape == "adapter").Sum(p => p.Length);

    public static EngineData Engine(VehicleDesign design, DesignLibrary library, string id) => design.Engines.Find(e => e.Id == id) is { } own ? EngineSolver.Build(own, library) : library.Engine(id).Data;

    private static void AddStages(VehicleData data, VehicleDesign design, DesignLibrary library, List<string> problems) {

        var sides = design.Side is { Count: > 0 } ? design.Side : null;
        var choices = design.Stages.Concat(sides is null ? [] : [sides.Stage]).ToList();
        var engines = choices.SelectMany(s => s.Engines.Select(e => e.Engine)).Distinct().ToDictionary(id => id, id => Engine(design, library, id));

        // From the top down, as each stage has to make room for the nozzles above it.
        var stages = new List<StageData>();
        var above = (StageData?)null;

        for (var i = design.Stages.Count - 1; i >= 0; i--) {

            var stage = StageBuilder.Build(design.Stages[i], library.Kit(design.Stages[i]), library, engines, above is null || above.Perch is not null ? 0 : Hang(above, engines) - library.Kit(design.Stages[i]).Stage.Gap, problems);

            // Doors that only Apollo's spacecraft opens would shut in whatever stands here instead.
            if (design.Own) {

                stage.Parts.RemoveAll(p => p.Jettison == "panels");

            }

            if (above is not null) {

                var kit = library.Kit(design.Stages[i]);

                if (kit.Capped && above.Perch is null) {

                    problems.Add($"{stage.Name} has a nose, so no stage can go on top of it.");

                }

                if (above.Perch is null) {

                    Adapt(stage, kit.Neck, above.Diameter, Finish(design.Stages[i], kit));

                }

            }

            stages.Insert(0, stage);
            above = stage;

        }

        var height = 0.0;

        var under = (StageData?)null;

        foreach (var stage in stages) {

            stage.Base = height - stage.Sink;

            // Hung on the side of the one below, or held up off the pad by its boosters.
            if (stage.Perch is [var x, var y, var z]) {

                stage.Base = (under?.Base ?? 0) + y;
                stage.Axis = [(under?.Axis[0] ?? 0) + x, (under?.Axis[1] ?? 0) + z];

            }

            height = stage.Base + stage.Length + stage.Gap;
            under = stage;

        }

        if (sides is not null) {

            data.Stages.AddRange(Sides(sides, stages[0], library, engines, problems));

        }

        CheckEngines(design, stages[0], sides?.Stage, library, engines, problems);

        data.Stages.AddRange(stages);
        data.Engines = [.. data.Stages.SelectMany(s => s.Engines.Select(e => e.Engine)).Distinct().Select(id => engines[id])];

    }

    private static string Finish(StageDesign stage, KitData kit) => stage.Finish.Length > 0 ? stage.Finish : kit.Finish;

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

                problems.Add($"{own.Name} has too much thrust: the limit for {cycle.Name.ToLowerInvariant()} is {cycle.MaxThrust / 1000:F0} kN.");

            }

        }

    }

    // Metres a stage's nozzles reach down below its base, with some to spare; 0 when they do not.
    private static double Hang(StageData stage, Dictionary<string, EngineData> engines) {

        var lowest = stage.Engines.Count == 0 ? 0 : stage.Engines.Min(m => m.Y - engines[m.Engine].Length);

        return lowest < -0.01 ? Gap - lowest + stage.Sink : stage.Sink;

    }

    // A cone from one hull's width to the next, carried by the lower stage.
    private static void Adapt(StageData stage, double neck, double diameter, string finish) {

        if (Math.Abs((neck > 0 ? neck : stage.Diameter) - diameter) < 0.02) {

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

        var kit = library.Kit(sides.Stage);
        var stage = StageBuilder.Build(sides.Stage, kit, library, engines, 0, problems);

        if (!kit.Capped) {

            var length = stage.Diameter * NoseLength;

            stage.Hull = stage.Model is { } model ? [new HullPieceData { Model = model }] : stage.Hull;
            stage.Model = null;
            stage.Hull.Add(new HullPieceData { Shape = "nose", Finish = Finish(sides.Stage, kit), Y = stage.Length, Foot = stage.Diameter, Length = length });
            stage.Length += length;
            stage.NoseLength = length;
            stage.NoseFineness = 0.7;

        }

        var radius = Ring(kit, core.Diameter, stage.Diameter);
        var turns = Turns(kit, sides.Count).Select(t => t + sides.TurnDeg).ToList();
        var closest = turns.Select((turn, i) => i > 0 ? turn - turns[i - 1] : turn + 360 - turns[^1]).Append(180).Min();

        if (radius * 2 * Math.Sin(closest * Math.PI / 360) < stage.Diameter * 1.02) {

            problems.Add($"{sides.Count} side boosters do not fit around the first stage.");

        }

        for (var i = 0; i < sides.Count; i++) {

            var one = StageBuilder.Copy(stage);
            var place = VehicleDefinition.OnRing(radius, turns[i] * Math.PI / 180, 0);

            one.Id = SideId(i + 1);
            one.Name = $"{stage.Name} {(char)('A' + i)}";
            one.Axis = [place.X, place.Z];
            one.Base = sides.Height * Trunk(core);

            if (kit.Facing) {

                one.Hull = one.Model is { } model ? [new HullPieceData { Model = model }] : one.Hull;
                one.Model = null;
                one.Hull.ForEach(p => p.YawDeg += turns[i]);

            }

            yield return one;

        }

    }

    // The payload on its adapter, and the fairing round both.
    private static void AddCargo(StageData top, KitData kit, CargoDesign cargo, DesignLibrary library, List<string> problems) {

        var payload = cargo.Payload.Length > 0 ? library.Payload(cargo.Payload) : null;
        var inside = top.NoseLength > 0;

        // A kit without any of its own borrows another's.
        var fairing = cargo.Fairing.Split('/') is [var other, var named]
            ? library.Kit(other).Fairings.Find(f => f.Id == named)
            : kit.Fairings.Concat(library.Kits.SelectMany(k => k.Fairings)).FirstOrDefault(f => f.Id == cargo.Fairing);
        var adapter = kit.Seat ?? library.Kits.First(k => k.Seat is not null).Seat!;
        var wide = cargo.FairingDiameter;
        var scale = fairing is null ? 0 : wide / fairing.Diameter;
        var length = (fairing?.Length ?? 0) * scale;
        var seatSize = top.Diameter / adapter.Diameter;

        // A ship with a nose of its own keeps its load behind it.
        var seat = inside ? top.Length - top.NoseLength * 1.15 : top.Length + adapter.Height * seatSize;

        if (payload is not null) {

            var room = inside ? top.NoseLength * 0.6 : length > 0 ? length * 0.55 : payload.Height * 3;
            var size = Math.Min(Math.Cbrt(cargo.Mass / payload.Mass), Math.Min(room / payload.Height, (inside || length <= 0 ? top.Diameter : wide) * 0.8 / payload.Width));

            if (!inside) {

                top.Parts.Add(new PartData { Id = "payload-seat", Model = adapter.Model, Y = top.Length, Scale = seatSize });
                top.DryMass += adapter.Mass * seatSize * seatSize;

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

        if (fairing is null || inside) {

            return;

        }

        if (wide < top.Diameter) {

            problems.Add("The fairing is narrower than the stage below it.");

        }

        top.Parts.Add(new PartData {

            Id = "fairing",
            Name = "Fairing half",
            Model = fairing.Model,
            Count = 2,
            Y = top.Length,
            Scale = scale,
            Mass = fairing.Mass / 2 * scale * scale,
            CenterOfMass = [wide * ShellMiddle, length * 0.42, 0],
            Jettison = "fairing",
            Push = [3.5, 0, 0],
            SpinDeg = [0, 0, -9],
            Body = new BodyData { Outline = fairing.Outline, Length = length, Diameter = wide, NoseLength = length * fairing.NoseShare, NoseFineness = 0.65 },

        });

    }

}
