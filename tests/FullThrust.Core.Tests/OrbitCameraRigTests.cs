using Brutal.Numerics;
using FullThrust.Core.Space;

namespace FullThrust.Core.Tests;

public class OrbitCameraRigTests {

    [Fact]
    public void CameraLooksAtTargetFromConfiguredDistance() {

        var rig = new OrbitCameraRig { Distance = 50, Yaw = 1.0, Pitch = 0.4 };
        var camera = new Camera();
        var target = new double3(6_471_000, 0, 0);

        rig.Apply(camera, target, target);

        var toTarget = double3.Normalize(target - camera.Position);

        Assert.Equal(50, double3.Distance(camera.Position, target), 1e-6);
        Assert.Equal(1.0, double3.Dot(toTarget, camera.Forward), 1e-9);
        Assert.True(double3.Dot(camera.Up, double3.UnitX) > 0);

    }

}
