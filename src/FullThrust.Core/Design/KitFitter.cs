using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Design;

// Gives a kit the legs or fins of another, with what those take to fly home on.
public static class KitFitter {

    private static readonly string[] Landings = [Endings.Sea, Endings.Ship, Endings.Pad];

    // `option` names the other kit and which of its options, as in new-glenn-booster/legs.
    public static KitData Fit(KitData kit, KitData from, string option) {

        var fitted = StageBuilder.Copy(kit);
        var own = from.Options.Find(o => o.Id == option.Split('/')[1]) ?? throw new InvalidDataException($"{from.Id} has no '{option}'.");
        var parts = StageBuilder.Copy(from.Stage.Parts.FindAll(p => p.Option == own.Id));
        var size = kit.Stage.Diameter / from.Stage.Diameter;
        var weight = kit.Stage.DryMass / from.Stage.DryMass;

        foreach (var part in parts) {

            // What sits near the top stays as far from it.
            part.Y = part.Y > from.Stage.Length / 2 ? kit.Stage.Length - (from.Stage.Length - part.Y) * size : part.Y * size;
            part.RingRadius *= size;
            part.Option = option;
            StageBuilder.Resize(part, size);

        }

        fitted.Stage.Parts.AddRange(parts);
        fitted.Stage.Thermal.Parts.AddRange(StageBuilder.Copy(from.Stage.Thermal.Parts.FindAll(t => parts.Exists(p => p.Id.StartsWith(t.Id)) && !fitted.Stage.Thermal.Parts.Exists(o => o.Id == t.Id))));
        fitted.Options.Add(new OptionData { Id = option, Name = own.Name, Mass = own.Mass * weight });
        fitted.Stage.DryMass += own.Mass * weight;

        if (!parts.Exists(p => p.Foot is not null)) {

            return fitted;

        }

        foreach (var ending in Landings.Intersect(from.Endings).Except(kit.Endings)) {

            fitted.Endings.Add(ending);
            fitted.Reserve[ending] = from.Reserve.GetValueOrDefault(ending) * weight;

        }

        foreach (var (leg, phase) in from.Flight) {

            fitted.Flight.TryAdd(leg, StageBuilder.Copy(phase));

        }

        fitted.Ship ??= from.Ship;

        return fitted;

    }

}
