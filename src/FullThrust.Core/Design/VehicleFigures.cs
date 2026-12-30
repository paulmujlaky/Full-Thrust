using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Design;

// One stage as it does its work: kilograms empty and full, seconds its engines run at full thrust, and m/s that gives in vacuum.
public readonly record struct StageFigures(double Dry, double Wet, double Burn, double Speed);

// What a vehicle amounts to: metres tall, kilograms and thrust over weight as it leaves the pad, and m/s in vacuum with every tank burned dry.
public sealed record VehicleFigures(double Height, double Mass, double Lift, double Speed, IReadOnlyList<StageFigures> Stages) {

    // Of its full thrust, what a core burns on average beside its boosters: it eases off soon after liftoff.
    private const double CoreShare = 0.65;

    public static VehicleFigures Of(VehicleDefinition vehicle) {

        var stages = new StageFigures[vehicle.Stages.Length];
        var above = vehicle.Stages.Sum(s => s.Data.DryMass + Load(vehicle, s)) + vehicle.Parts.Sum(p => p.Data.Mass);
        var start = above;
        var speed = 0.0;
        var sides = vehicle.Stages.Where(s => s.Side).ToList();
        var core = vehicle.Stages.First(s => !s.Side);

        // Boosters burn beside the first stage, which goes on alone with what they leave it.
        var ahead = 0.0;

        if (sides.Count > 0) {

            var flow = sides.Sum(s => Flow(vehicle, s));
            var burn = flow > 0 ? sides.Sum(s => Load(vehicle, s)) / flow : 0;
            var share = sides.Exists(s => s.Engines.Any(e => vehicle.Engines[e].Engine.Solid)) ? 1 : CoreShare;

            ahead = Math.Min(Flow(vehicle, core) * burn * share, Load(vehicle, core));

            var burned = sides.Sum(s => Load(vehicle, s)) + ahead;
            var thrust = sides.Sum(s => Thrust(vehicle, s, 0)) + Thrust(vehicle, core, 0) * share;
            var gained = burned > 0 ? thrust / ((flow * burn + ahead) / Math.Max(burn, 1e-6)) * Math.Log(above / (above - burned)) : 0;

            foreach (var side in sides) {

                stages[side.Index] = new StageFigures(side.Data.DryMass, side.Data.DryMass + Load(vehicle, side), burn, gained);

            }

            above -= burned + sides.Sum(s => s.Data.DryMass);
            speed += gained;

        }

        foreach (var stage in vehicle.Stages.Where(s => !s.Side)) {

            var load = Load(vehicle, stage);
            var left = load - (stage == core ? ahead : 0);
            var flow = Flow(vehicle, stage);
            var gained = flow > 0 ? Thrust(vehicle, stage, 0) / flow * Math.Log(above / (above - left)) : 0;

            stages[stage.Index] = new StageFigures(stage.Data.DryMass, stage.Data.DryMass + load, flow > 0 ? load / flow : 0, gained);
            above -= left + stage.Data.DryMass;
            speed += gained;

        }

        var lift = vehicle.Stages.Where(s => s.Side || s.Base == 0).SelectMany(s => s.Engines).Select(e => vehicle.Engines[e].Engine).Sum(e => e.ThrustAt(EngineDefinition.SeaLevelPressure) * (e.Solid ? e.GrainAt(0) : 1));

        return new VehicleFigures(Top(vehicle), start, lift / (start * EngineDefinition.StandardGravity), speed, stages);

    }

    // Metres from its foot to its tip, whatever rides on it.
    public static double Top(VehicleDefinition vehicle) => vehicle.Crowns.Select(p => vehicle.Parts[p].Position.Y + vehicle.Parts[p].Data.Body!.Length).Append(vehicle.Stages.Max(s => s.Top)).Max();

    private static double Load(VehicleDefinition vehicle, StageDefinition stage) => stage.Tanks.Where(t => !vehicle.Tanks[t].Reserve).Sum(t => vehicle.Tanks[t].Capacity);

    private static double Flow(VehicleDefinition vehicle, StageDefinition stage) => stage.Engines.Sum(e => vehicle.Engines[e].Engine.MassFlow * vehicle.Engines[e].Engine.Share);

    private static double Thrust(VehicleDefinition vehicle, StageDefinition stage, double pressure) => stage.Engines.Sum(e => vehicle.Engines[e].Engine.ThrustAt(pressure) * vehicle.Engines[e].Engine.Share);

}
