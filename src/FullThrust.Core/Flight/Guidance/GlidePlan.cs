using Brutal.Numerics;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight.Guidance;

// What a glide is flown to: the way down to the strip and the speeds for it, from the craft's landing phase and what it weighs.
public readonly struct GlidePlan {

    private const double Degree = Math.PI / 180;

    // Radians still to turn past which it is laid round the other way instead, so that no one flies a whole circle.
    private const double Longest = 300 * Degree;

    // Metres to the cone past which it comes round to it all along the way.
    private const double Afar = 400_000;

    // Metres over the runway at which the nearer of its two cones ends, for a craft that is low (PUB).
    private const double NearEnd = 1830;

    // Closer is how many metres nearer the strip than usual the steep slope is to end.
    public GlidePlan(GuideContext context, double closer = 0) {

        var phase = context.Vessel.Vehicle.Data.Phases.Find(static p => p.Program == "glide-landing") ?? context.Phase;
        var heavy = context.Mass > phase.Get("heavy", 100_700);

        Slope = new GlideSlope(phase.Get("aim", -2286) + closer, phase.Get("inner", 305), phase.Get(heavy ? "heavyAngle" : "angle", heavy ? 18 : 20) * Degree);
        Pressure = phase.Get("pressure", 13_646);
        Touch = phase.Get(heavy ? "heavyTouch" : "touch", heavy ? 105.5 : 100.3);
        Speed = Math.Sqrt(2 * Pressure / EngineDefinition.SeaLevelDensity) + phase.Get("faster", 5);

    }

    public readonly GlideSlope Slope;

    // Pascals of oncoming air as it takes up the steep slope, metres a second as shown that it keeps down it, and that it is to touch down at.
    public readonly double Pressure;
    public readonly double Speed;
    public readonly double Touch;

    // Metres along the strip where the steep slope is taken up.
    public double Handover => Slope.Aim - GlideProfile.Handover / Math.Tan(Slope.Angle);

    public double ConeEnd(bool near) => Slope.Aim - (near ? NearEnd : GlideProfile.ConeEnd) / Math.Tan(Slope.Angle);

    // Lays the cone if there is none, and works out what is left to fly round it and how far off its beginning lies.
    public void Lay(GuideContext context, ref GlideState glide, in GlideSight sight) {

        if (sight.Strip is not { } strip) {

            return;

        }

        if (!glide.Coned) {

            glide.ConeEnd = ConeEnd(false);
            glide.ConeRadius = GlideCone.Radius;
            glide.Hand = Side(sight, glide.ConeEnd);
            glide.Turn = double.NaN;
            glide.Coned = true;

        }

        var cone = new GlideCone(glide.ConeEnd, glide.Hand, glide.ConeRadius);

        if (!cone.Tangent(sight.Along, sight.Side, glide.Turn, out var turn, out var distance)) {

            turn = cone.TurnAt(sight.Along, sight.Side, double.IsNaN(glide.Turn) ? Math.PI : glide.Turn);
            distance = 0;

        }

        var (x, z) = cone.Point(turn);

        glide.Turn = turn;
        glide.Off = distance > 0 && glide.Leg != GlideLeg.Align ? Bearing(context, sight, strip.At(x, 0, z)) : Math.IEEERemainder(cone.Heading(turn) - sight.Heading, Math.Tau);

        // Coming round to it takes a while longer than going straight there: from afar all the way is one bend.
        var round = Math.Min(sight.Speed * sight.Speed / (sight.Weight + 1) / 0.7, 60_000);
        var off = Math.Abs(glide.Off);
        var bend = Math.Min(off, 0.8);
        var longer = distance > Afar ? distance * (bend / Math.Max(Math.Sin(bend), 1e-3) - 1) : distance > cone.Inner ? round * (off - Math.Sin(off)) : 0;

        glide.Range = distance + longer + (turn > 0 ? cone.Arc(turn) - cone.End : -x);

    }

    // Whether another way round would now be better, before it has come near.
    public static bool Roundabout(in GlideState glide) => glide.Turn > Longest + 10 * Degree || glide.Turn < -5 * Degree;

    // Round the side that has it turn over the field, unless that is nearly a whole circle.
    private static double Side(in GlideSight sight, double end) {

        new GlideCone(end, 1, GlideCone.Radius).Tangent(sight.Along, sight.Side, double.NaN, out var right, out _);
        new GlideCone(end, -1, GlideCone.Radius).Tangent(sight.Along, sight.Side, double.NaN, out var left, out _);

        return right > left == Math.Max(right, left) <= Longest ? 1 : -1;

    }

    // Radians to the right of the way it goes over the ground that a place fixed to the body lies.
    public static double Bearing(GuideContext context, in GlideSight sight, double3 place) {

        var to = context.Body.RotationAt(context.Time) * place - context.Position;
        var ground = context.AirVelocity + context.Vessel.Environment.Wind;
        var ahead = double3.NormalizeOrZero(GuideMath.Horizontal(ground, context.Up));

        return Math.Atan2(double3.Dot(to, double3.Cross(ahead, context.Up)), double3.Dot(to, ahead));

    }

}

// Points along the way still ahead of a glide, for whoever draws it.
public static class GlideWay {

    // Radians between two points round the cone, and shares of the way between those of a straight.
    private const double Bend = 0.12;
    private const int Straight = 6;

    // Fills in places on the ground along the way left, fixed to the body and nearest first, and returns how many. The way begins at the craft's own.
    public static int Points(in GlideState glide, Runway strip, Span<double3> places) {

        if (places.Length < 2 || !glide.Coned) {

            return 0;

        }

        var count = 0;
        var (along, side) = (glide.Along, glide.Side);

        void Put(Span<double3> places, double x, double z) {

            if (count < places.Length) {

                places[count++] = strip.At(x, 0, z);

            }

        }

        Put(places, along, side);

        if (glide.Leg < GlideLeg.Prefinal) {

            var cone = new GlideCone(glide.ConeEnd, glide.Hand, glide.ConeRadius);
            var turn = double.IsNaN(glide.Turn) ? 0 : Math.Max(glide.Turn, 0);
            var (x, z) = cone.Point(turn);

            for (var i = 1; i < Straight; i++) {

                var share = i / (double)Straight;

                Put(places, along + (x - along) * share, side + (z - side) * share);

            }

            var steps = Math.Clamp((int)Math.Ceiling(turn / Bend), 1, Math.Max(places.Length - count - 3, 1));

            for (var i = 0; i <= steps; i++) {

                (x, z) = cone.Point(turn * (1 - i / (double)steps));
                Put(places, x, z);

            }

        }

        if (along < 0) {

            Put(places, 0, 0);

        }

        Put(places, strip.Length, 0);

        return count;

    }

}
