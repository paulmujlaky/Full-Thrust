using Brutal.Numerics;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight;

public enum AirflowSite {

    // Just ahead of where the nose meets the straight hull: the air has turned away furthest there.
    Shoulder,

    // The open ring between two stages.
    Ring,

    // The edge of a flat end that leads, and the hollow the air leaves behind the other.
    Engines,
    Wake,

    // Off the trailing edge of a folded flap, and behind a fin.
    Flap,
    Fin,

    // The core of the vortex that a loaded fin or flap sheds.
    Tip,

}

// A place where air speeds up round the hull and its pressure is least, in the vehicle frame.
public readonly record struct AirflowStation(AirflowSite Site, double3 Position, double Radius, double Suction) {

    // Away from the hull; zero for what goes all the way round it.
    public double3 Outward { get; init; }

    // Metres over which the pressure falls on the way there, and over which it comes back where no shock does it at once.
    public double Fall { get; init; }

    public double Recovery { get; init; }

    // Metres upstream in which the hull narrows to a point; zero where it is straight.
    public double Nose { get; init; }

    // Metres downstream at which a shock brings the pressure back.
    public double Shock { get; init; }

}

// How the air meets a vessel, read off its state.
public readonly record struct Airflow(double3 Downstream, bool NoseFirst, double AngleOfAttack, double3 Windward) {

    // Past this the hull lies across the air, and nothing goes round it evenly.
    private const double Across = 35 * Math.PI / 180;

    // Its reach squared over its area, at the most.
    private const double MostSlender = 25;

    // Of a vortex core about a tenth of the chord wide, per square of the lift coefficient, and the share of all there is that a core may take.
    private const double CoreSuction = 1.2;
    private const double DeepestCore = 0.8;

    // Mach numbers and the fall in pressure there, as a share of dynamic pressure.
    private static readonly double[] ShoulderCurve = [0.60, 0.20, 0.80, 0.33, 0.95, 0.48, 1.02, 0.42, 1.12, 0.24, 1.30, 0.12, 2.00, 0.03];
    private static readonly double[] RingCurve = [0.60, 0.12, 0.85, 0.34, 0.98, 0.48, 1.08, 0.38, 1.20, 0.18, 1.50, 0.07, 2.50, 0.02];
    private static readonly double[] FlapCurve = [0.60, 0.12, 0.85, 0.32, 0.98, 0.46, 1.08, 0.36, 1.20, 0.17, 1.50, 0.06, 2.50, 0.02];
    private static readonly double[] FinCurve = [0.50, 0.30, 0.80, 0.50, 1.00, 0.62, 1.30, 0.46, 2.00, 0.27, 3.00, 0.14, 4.00, 0.08];
    private static readonly double[] EdgeCurve = [0.40, 0.45, 0.80, 0.80, 1.00, 0.72, 1.30, 0.46, 2.00, 0.24, 3.00, 0.12, 4.00, 0.07];
    private static readonly double[] WakeCurve = [0.60, 0.13, 0.90, 0.22, 1.05, 0.34, 1.30, 0.25, 2.00, 0.14, 3.00, 0.08, 4.00, 0.05];

    // Radii downstream at which the shock stands: it moves aft as the vessel nears the speed of sound.
    private static readonly double[] ShockCurve = [0.70, 0.1, 0.85, 0.3, 0.95, 0.7, 1.00, 1.1, 1.06, 1.9, 1.15, 3.2, 1.40, 6.0];

    public static Airflow Of(Vessel vessel) {

        var speed = vessel.Environment.AirSpeed;

        if (speed < 1) {

            return new Airflow(-double3.UnitY, true, 0, double3.Zero);

        }

        var ahead = doubleQuat.Conjugate(vessel.Rotation) * vessel.Environment.AirVelocity / speed;
        var side = new double3(ahead.X, 0, ahead.Z);
        var sine = side.Length();

        return new Airflow(-ahead, ahead.Y >= 0, Math.Asin(Math.Min(sine, 1)), sine > 1e-6 ? side / sine : double3.Zero);

    }

    // The least pressure a flow can fall to: none at all.
    public static double Vacuum(double mach) => 2 / (1.4 * mach * mach);

    public static void Stations(Vessel vessel, List<AirflowStation> stations) {

        stations.Clear();

        var bottom = vessel.LowestStage;
        var top = vessel.HighestStage;
        var mach = vessel.Environment.Mach;

        if (bottom < 0 || mach < 0.05) {

            return;

        }

        var flow = Of(vessel);
        var stages = vessel.Vehicle.Stages;

        if (flow.AngleOfAttack < Across) {

            var even = 1 - flow.AngleOfAttack / Across;

            if (flow.NoseFirst) {

                var crown = vessel.Crown;
                var nose = crown?.NoseLength ?? stages[top].Data.NoseLength;
                var wide = crown?.Radius ?? stages[top].Radius;
                var turned = 0.9 * nose;
                var fall = Math.Max(0.55 * nose, 0.5 * wide);

                Around(AirflowSite.Shoulder, (crown?.Top ?? stages[top].Top) - turned, stages[top].Axis, wide, ShoulderCurve, even, new AirflowStation { Fall = fall, Recovery = 1.5 * wide, Nose = turned });

                // The air follows a wide fairing's boat tail in to the stage under it.
                if (crown is { NoseLength: > 0 } && wide > stages[top].Radius * 1.05) {

                    Around(AirflowSite.Ring, crown.Value.Foot, stages[top].Axis, stages[top].Radius, RingCurve, even, new AirflowStation { Fall = 0.7 * wide, Recovery = 1.6 * wide });

                }

                for (var s = 0; s < stages.Length; s++) {

                    if (vessel.Aside(s)) {

                        var tip = stages[s].Data.NoseLength;

                        Around(AirflowSite.Shoulder, stages[s].Top - 0.9 * tip, stages[s].Axis, stages[s].Radius, ShoulderCurve, even, new AirflowStation { Fall = Math.Max(0.55 * tip, 0.5 * stages[s].Radius), Recovery = 1.5 * stages[s].Radius, Nose = 0.9 * tip });

                    }

                }

                for (var s = bottom; s < top; s++) {

                    var radius = stages[s].Radius;

                    Around(AirflowSite.Ring, stages[s].Top - 0.6 * radius, stages[s].Axis, radius, RingCurve, even, new AirflowStation { Fall = 0.7 * radius, Recovery = 1.6 * radius });

                }

            } else {

                // Exhaust blown into the wind pushes the air aside before it reaches the edge.
                var area = Math.PI * stages[bottom].Radius * stages[bottom].Radius;
                var blown = vessel.Thrust / Math.Max(vessel.Environment.DynamicPressure * area, 1);
                var radius = stages[bottom].Radius;

                Around(AirflowSite.Engines, stages[bottom].Base + 0.2 * radius, stages[bottom].Axis, radius, EdgeCurve, Math.Sqrt(even) * Math.Exp(-blown / 0.8), new AirflowStation { Fall = 0.3 * radius, Recovery = 1.6 * radius });
                Around(AirflowSite.Wake, stages[top].Top, stages[top].Axis, stages[top].Radius, WakeCurve, Math.Sqrt(even), default);

            }

        }

        for (var p = 0; p < vessel.Parts.Length; p++) {

            if (vessel.Parts[p] && vessel.Vehicle.Parts[p].Data.Surface is { } surface) {

                AddSurface(vessel, p, surface, flow, stations);

            }

        }

        void Around(AirflowSite site, double y, double3 axis, double radius, double[] curve, double share, AirflowStation shape) {

            stations.Add(shape with { Site = site, Position = axis + new double3(0, y, 0), Radius = radius, Suction = Read(curve, mach) * share, Shock = Read(ShockCurve, mach) * radius });

        }

    }

    private static void AddSurface(Vessel vessel, int part, SurfaceData surface, in Airflow flow, List<AirflowStation> stations) {

        var mach = vessel.Environment.Mach;
        var pose = vessel.PartPoses[part];
        var center = VehicleDefinition.Vector(surface.Center, "center");
        var normal = double3.Normalize(VehicleDefinition.Vector(surface.Normal, "normal"));
        var middle = pose.Position + pose.Rotation * center;
        var outward = double3.Normalize(new double3(middle.X, 0, middle.Z) - vessel.Vehicle.Stages[vessel.Vehicle.Parts[part].Stage].Axis);
        var folds = surface.Requires is not null;
        var deployed = vessel.GroupDeployed(vessel.Vehicle.GroupIndex(surface.Requires));

        // Twice as far out as its middle, and as wide as its area then makes it.
        var span = 2 * center.Length();

        // One placed by its own middle or its vehicle's does not say how far out it reaches.
        if (span == 0 || span * span > MostSlender * surface.Area) {

            span = Math.Sqrt(surface.Area);

        }

        var width = surface.Area / span;

        if (flow.AngleOfAttack < Across) {

            // Built to stand in the wind, a fin on the way up only slips through it.
            var curve = folds ? FlapCurve : FinCurve;
            var share = folds || !flow.NoseFirst ? 1 : 0.8;
            var radius = folds ? span * 0.8 : span * 0.5;
            var root = folds ? pose.Position + flow.Downstream * (width * 0.45) : flow.NoseFirst ? middle + flow.Downstream * radius : middle;

            stations.Add(new AirflowStation(folds ? AirflowSite.Flap : AirflowSite.Fin, root, radius, Read(curve, mach) * share) {

                Outward = outward,
                Fall = radius,
                Recovery = 2 * radius,
                Shock = Read(ShockCurve, mach) * span * 0.5,

            });

        }

        var sine = double3.Dot(flow.Downstream, pose.Rotation * normal);
        var lift = surface.Slope * sine * Math.Max(1 - sine * sine, 0) * deployed;
        var core = Math.Min(CoreSuction * lift * lift, DeepestCore * Vacuum(mach));

        if (core < 0.02) {

            return;

        }

        foreach (var tip in surface.Tips) {

            stations.Add(new AirflowStation(AirflowSite.Tip, pose.Position + pose.Rotation * VehicleDefinition.Vector(tip, "tips"), 0.07 * span, core) { Outward = outward });

        }

    }

    private static double Read(double[] curve, double mach) {

        if (mach <= curve[0]) {

            return curve[1] * mach / curve[0];

        }

        for (var i = 2; i < curve.Length; i += 2) {

            if (mach < curve[i]) {

                return double.Lerp(curve[i - 1], curve[i + 1], (mach - curve[i - 2]) / (curve[i] - curve[i - 2]));

            }

        }

        return curve[^1];

    }

}
