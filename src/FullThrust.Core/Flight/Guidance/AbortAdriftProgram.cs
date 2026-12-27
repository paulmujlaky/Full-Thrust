using Brutal.Numerics;

namespace FullThrust.Core.Flight.Guidance;

// Too few engines for any runway: what is left softens the fall, and then the tank goes. The Shuttle's own contingency (PUB).
public sealed class AbortAdriftProgram : GuideProgram {

    // Climb in metres a second from which more speed ahead does more good than more height.
    private const double Rising = 405;

    // Metres up at which it must have its nose high without the tank, and seconds before that it lets go (EST).
    private const double Thick = 55_000;
    private const double Early = 45;

    public override bool Update(GuideContext context, ref GuideState state) {

        AbortCraft.Dump(context, state);
        state.HasAttitude = true;

        if (state.Step > 0) {

            state.Throttle = 0;

            return false;

        }

        var climb = double3.Dot(context.AirVelocity, context.Up);
        var way = double3.Normalize(GuideMath.Horizontal(context.AirVelocity, context.Up));
        var pitch = Math.PI / 2 * (1 - GuideMath.Smooth(climb, 0, Rising));

        // On its back under the tank if that is how it comes, for there is no time to roll.
        var over = context.Up * Math.Cos(pitch) - way * Math.Sin(pitch);
        var belly = context.Vessel.Rotation * double3.UnitX;

        state.Attitude = GuideMath.Attitude(way * Math.Cos(pitch) + context.Up * Math.Sin(pitch), over * (double3.Dot(over, belly) < 0 ? -1 : 1));
        state.Engines = context.Phase.Engines.Count > 0 ? context.Phase.Engines[0] : 0;
        state.Throttle = context.Limited(context.Phase.Get("maxG", 3));
        state.EventTime = 0;

        return false;

    }

    public override bool Ready(GuideContext context, in GuideState state) {

        var climb = double3.Dot(context.AirVelocity, context.Up);

        return context.Drawn() < 500 || context.OwnFlow() <= 0 || climb < 0 && context.Vessel.Environment.Altitude + climb * Early < Thick;

    }

}
