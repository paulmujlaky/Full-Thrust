using Brutal.Numerics;

namespace FullThrust.Core.Simulation;

public struct StateVector {

    public double3 Position;
    public double3 Velocity;

    public StateVector(double3 position, double3 velocity) {

        Position = position;
        Velocity = velocity;

    }

    // Radians the path leans from the equator of a body that turns about an axis.
    public readonly double Inclination(double3 axis) => Math.Acos(Math.Clamp(double3.Dot(double3.NormalizeOrZero(double3.Cross(Position, Velocity)), double3.NormalizeOrZero(axis)), -1, 1));

}

public interface IOrbitPropagator {

    StateVector Propagate(in StateVector state, double gravitationalParameter, double deltaTime);

}
