using Brutal.Numerics;
using FullThrust.Core.Space;

namespace FullThrust.Core.Physics;

// Rigid bodies without contacts, integrated in doubles: enough to rehearse a flight, which touches nothing until it is over.
public sealed class FreeRigidBodyWorld : IRigidBodyWorld {

    private sealed class Body {

        public MassDistribution Mass;
        public RigidBodyState State;
        public double3 Force;
        public double3 Torque;
        public bool Dynamic;

    }

    private readonly List<Body?> _bodies = [];

    public int BodyCount => _bodies.Count(b => b is not null);

    public int CreateDynamic(ReadOnlySpan<ShapeElement> shape, in MassDistribution mass, in RigidBodyState state) => Add(new Body { Mass = mass, State = state, Dynamic = true });

    public int CreateKinematic(ReadOnlySpan<ShapeElement> shape, double3 position, doubleQuat rotation, double friction = 0.8) => Add(new Body());

    public int CreateKinematicHeightField(in HeightGrid shape, double3 position, doubleQuat rotation) => Add(new Body());

    private int Add(Body body) {

        _bodies.Add(body);

        return _bodies.Count - 1;

    }

    public void SetHeightField(int body, in HeightGrid shape) { }

    public void Destroy(int body) => _bodies[body] = null;

    public void SetShape(int body, ReadOnlySpan<ShapeElement> shape, double3 centerOfMass) { }

    public void SetMass(int body, in MassDistribution mass) => _bodies[body]!.Mass = mass;

    public RigidBodyState GetState(int body) {

        var b = _bodies[body]!;
        var state = b.State;

        state.CenterOfMass = state.Position + state.Rotation * b.Mass.CenterOfMass;

        return state;

    }

    public void SetState(int body, in RigidBodyState state) => _bodies[body]!.State = state;

    public void MoveKinematic(int body, double3 position, doubleQuat rotation, double deltaTime) { }

    public void AddForceAndTorque(int body, double3 force, double3 torque) {

        _bodies[body]!.Force += force;
        _bodies[body]!.Torque += torque;

    }

    public void ShiftFrame(double3 positionDelta, double3 velocityDelta) {

        foreach (var body in _bodies) {

            if (body is not null) {

                body.State.Position -= positionDelta;
                body.State.LinearVelocity -= velocityDelta;

            }

        }

    }

    public void Step(double deltaTime) {

        foreach (var body in _bodies) {

            if (body is null || !body.Dynamic) {

                continue;

            }

            ref var state = ref body.State;
            var center = state.Position + state.Rotation * body.Mass.CenterOfMass;
            var toLocal = doubleQuat.Conjugate(state.Rotation);
            var inertia = body.Mass.Inertia.Diagonal;
            var rate = toLocal * state.AngularVelocity;
            var torque = toLocal * body.Torque - double3.Cross(rate, rate * inertia);

            state.LinearVelocity += body.Force / body.Mass.Mass * deltaTime;
            state.AngularVelocity = state.Rotation * (rate + torque / inertia * deltaTime);
            state.Rotation = SpaceMath.Integrate(state.Rotation, state.AngularVelocity, deltaTime);
            state.Position = center + state.LinearVelocity * deltaTime - state.Rotation * body.Mass.CenterOfMass;

            body.Force = double3.Zero;
            body.Torque = double3.Zero;

        }

    }

    public void Dispose() { }

}
