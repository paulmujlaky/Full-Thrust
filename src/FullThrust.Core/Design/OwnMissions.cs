namespace FullThrust.Core.Design;

// Missions for a rocket the player has built, made to fit what it is: which of its stages can come home, and from which pads.
public static class OwnMissions {

    // Of the ways home, the one a stage takes if it can.
    private static readonly string[] Homes = [Endings.Ship, Endings.Pad, Endings.Tower, Endings.Sea];

    private static readonly OrbitStepDesign[] Transfer = [new() { Do = "reach", Perigee = 185_000, Apogee = 185_000 }, new() { Do = "change", Perigee = 185_000, Apogee = 35_786_000, At = "equator" }];

    // Those that some pad it fits on can fly.
    public static List<MissionDesign> For(VehicleDesign vehicle, DesignLibrary library) => [.. new[] {

        Make(vehicle, library, "low-orbit", "low Earth orbit", 0, [Reach(250_000)], true),
        Make(vehicle, library, "station-orbit", "space station orbit", 51.6, [Reach(210_000)], true),
        Make(vehicle, library, "polar-orbit", "polar orbit", 90, [Reach(500_000)], true),
        Make(vehicle, library, "transfer-orbit", "geostationary transfer orbit", 0, Transfer, false),

    }.OfType<MissionDesign>()];

    private static OrbitStepDesign Reach(double height) => new() { Do = "reach", Perigee = height, Apogee = height };

    private static MissionDesign? Make(VehicleDesign vehicle, DesignLibrary library, string id, string where, double inclination, OrbitStepDesign[] way, bool down) {

        if (library.Sites.Where(s => s.Takes(vehicle, library) && MissionChoices.Flies(s, inclination)).MinBy(s => s.Widest) is not { } site) {

            return null;

        }

        var last = vehicle.Stages[^1];
        var loaded = vehicle.Cargo is { Payload.Length: > 0 };

        var mission = new MissionDesign {

            Id = id,
            Name = $"{(loaded ? "Satellite" : "Flight")} to {where}",
            Site = site.Id,
            Climb = new ClimbDesign { MaxLoad = 4 },
            Inclination = inclination,
            Steps = [.. way.Select(StageBuilder.Copy), new OrbitStepDesign { Do = "coast", Minutes = 5 }],

        };

        if (loaded) {

            mission.Steps.Add(new OrbitStepDesign { Do = "release" });

        }

        if (down) {

            mission.Steps.AddRange([new OrbitStepDesign { Do = "coast", Minutes = 20 }, new OrbitStepDesign { Do = "dispose" }]);

        }

        // Only a stage with legs or fins is meant to come back, and the pads left for the core depend on the boosters.
        foreach (var (stage, name) in (vehicle.Side is { Count: > 0 } side ? new[] { (side.Stage, "side") } : []).Concat(vehicle.Stages.SkipLast(1).Select(s => (s, s.Id)))) {

            var ways = MissionChoices.For(vehicle, mission, name, library);
            var lower = name == "side" || stage == vehicle.Stages[0];
            var home = lower && stage.Options.Count > 0 ? Homes.FirstOrDefault(ways.Contains) : null;

            mission.Endings.Add(new EndingDesign { Stage = name, Do = home ?? Endings.Expend });

        }

        mission.Endings.Add(new EndingDesign { Stage = last.Id, Do = down ? Endings.Expend : Endings.Stay });
        mission.Description = Describe(mission);

        return mission;

    }

    private static string Describe(MissionDesign mission) => mission.Endings.Count(e => Homes.Contains(e.Do)) switch {

        0 => "No stage is recovered.",
        1 when mission.Ending("side").Do != Endings.Expend => "The side boosters land.",
        1 => "The first stage lands.",
        _ => "The first stage and its boosters land.",

    };

}
