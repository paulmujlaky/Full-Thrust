using Brutal.Numerics;

namespace FullThrust.Core.Rendering;

// The body under the camera for one frame: what stands on it holds still in this frame while the world turns and the origin floats.
public readonly struct GroundFrame {

    public readonly int Body;

    // From the ground's axes to the world's.
    public readonly doubleQuat Rotation;

    // The body's centre in the world, and the camera's place over it in the ground's axes.
    public readonly double3 Center;
    public readonly double3 Eye;

    private readonly doubleQuat _toGround;

    public GroundFrame(int body, doubleQuat rotation, double3 center, double3 camera) {

        Body = body;
        Rotation = rotation;
        Center = center;
        _toGround = doubleQuat.Conjugate(rotation);
        Eye = _toGround * (camera - center);

    }

    public double3 Point(double3 world) => _toGround * (world - Center);

    public double3 Direction(double3 world) => _toGround * world;

    public doubleQuat Turn(doubleQuat world) => _toGround * world;

}
