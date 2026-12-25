using Brutal.Numerics;

namespace FullThrust.Core.Physics;

public struct InertiaTensor {

    public double Xx;
    public double Yy;
    public double Zz;

    public double Xy;
    public double Xz;
    public double Yz;

    // Axis along Y, matching how parts stack.
    public static InertiaTensor SolidCylinder(double mass, double radius, double height) {

        var transverse = mass * (3 * radius * radius + height * height) / 12;

        return new InertiaTensor { Xx = transverse, Yy = 0.5 * mass * radius * radius, Zz = transverse };

    }

    public void Add(in InertiaTensor other) {

        Xx += other.Xx;
        Yy += other.Yy;
        Zz += other.Zz;
        Xy += other.Xy;
        Xz += other.Xz;
        Yz += other.Yz;

    }

    // Parallel-axis term for a mass whose own centre sits `offset` from the reference point.
    public void AddOffset(double mass, double3 offset) {

        Xx += mass * (offset.Y * offset.Y + offset.Z * offset.Z);
        Yy += mass * (offset.X * offset.X + offset.Z * offset.Z);
        Zz += mass * (offset.X * offset.X + offset.Y * offset.Y);
        Xy -= mass * offset.X * offset.Y;
        Xz -= mass * offset.X * offset.Z;
        Yz -= mass * offset.Y * offset.Z;

    }

    public readonly double3 Multiply(double3 v) {

        return new double3(Xx * v.X + Xy * v.Y + Xz * v.Z, Xy * v.X + Yy * v.Y + Yz * v.Z, Xz * v.X + Yz * v.Y + Zz * v.Z);

    }

    public readonly double3 Diagonal => new(Xx, Yy, Zz);

    // Moments about the axes the body turns about without wobbling, and the turn from those axes to its own (Jacobi's method).
    public readonly double3 Principal(out doubleQuat axes) {

        var tensor = this;

        axes = doubleQuat.Identity;

        for (var sweep = 0; sweep < 12; sweep++) {

            var largest = Math.Max(Math.Abs(tensor.Xy), Math.Max(Math.Abs(tensor.Xz), Math.Abs(tensor.Yz)));

            if (largest <= 1e-9 * (Math.Abs(tensor.Xx) + Math.Abs(tensor.Yy) + Math.Abs(tensor.Zz))) {

                break;

            }

            var (axis, angle) = largest == Math.Abs(tensor.Xy) ? (double3.UnitZ, 0.5 * Math.Atan2(2 * tensor.Xy, tensor.Xx - tensor.Yy))
                : largest == Math.Abs(tensor.Xz) ? (double3.UnitY, 0.5 * Math.Atan2(2 * tensor.Xz, tensor.Zz - tensor.Xx))
                : (double3.UnitX, 0.5 * Math.Atan2(2 * tensor.Yz, tensor.Yy - tensor.Zz));

            axes = doubleQuat.Normalize(axes * doubleQuat.CreateFromAxisAngle(axis, angle));
            tensor = Turned(axes);

        }

        return tensor.Diagonal;

    }

    // The same body measured along other axes.
    private readonly InertiaTensor Turned(doubleQuat axes) {

        var x = axes * double3.UnitX;
        var y = axes * double3.UnitY;
        var z = axes * double3.UnitZ;
        var (ix, iy, iz) = (Multiply(x), Multiply(y), Multiply(z));

        return new InertiaTensor { Xx = double3.Dot(x, ix), Yy = double3.Dot(y, iy), Zz = double3.Dot(z, iz), Xy = double3.Dot(x, iy), Xz = double3.Dot(x, iz), Yz = double3.Dot(y, iz) };

    }

}
