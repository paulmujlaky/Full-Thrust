using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Core.Vehicles;

namespace FullThrust.Game.Flight.Effects;

// What leaves the ports in the hull and holds together: short white puffs of chilled vapour in thick air, and ice crystals off a propellant dump in space.
public sealed partial class PuffSystem {

    // Ambient pressures, in pascals, between which a jet turns from a wide clear fan into a puff of vapour.
    private const double ThinAir = 1_500;
    private const double ThickAir = 9_000;

    // Puffs a second from an open thruster, the most of them at once, and crystals a second from an open dump vent.
    private const double SpurtRate = 34;
    private const int MostSpurts = 130;
    private const double CrystalRate = 12;
    private const int MostCrystals = 170;

    private int _spurtCount;
    private int _crystalCount;

    private void ReleaseGas(double deltaTime) {

        TumbleCrystals();

        foreach (var vessel in _simulation.Vessels) {

            var thickness = Math.Clamp((vessel.Environment.Air.Pressure - ThinAir) / (ThickAir - ThinAir), 0, 1);

            for (var p = 0; p < vessel.Valves.Length; p++) {

                ref readonly var valve = ref vessel.Valves[p];
                var port = vessel.Vehicle.Ports[p];

                if (valve.Level <= 0 || !vessel.Stages[port.Stage]) {

                    continue;

                }

                for (var n = Births(SpurtRate * thickness * (port.Kind == PortKind.Bleed ? 0.4 * valve.Level : 1) * deltaTime); n > 0 && _spurtCount < MostSpurts; n--) {

                    Add(FromPort(vessel, port, port.Kind == PortKind.Steer ? 58 : 24, 0.16) with {

                        Radius = (float)(port.Radius * 2.5),
                        Growth = (float)Range(3.5, 6),
                        Drag = 3.4f,
                        Weight = 0.1f,
                        Life = (float)Range(0.45, 0.9),
                        Opacity = (float)(Range(0.24, 0.38) * thickness),
                        Albedo = Steam,

                    });

                    _spurtCount++;

                }

                if (port.Kind != PortKind.Dump) {

                    continue;

                }

                for (var n = Births(CrystalRate * (1 - thickness) * valve.Level * deltaTime); n > 0 && _crystalCount < MostCrystals; n--) {

                    Add(FromPort(vessel, port, Range(16, 52), 0.34) with {

                        Radius = (float)(0.012 + 0.03 * Math.Pow(_random.NextDouble(), 4)),
                        Weight = 1,
                        Life = (float)Range(2.2, 4.5),
                        Opacity = 1,
                        Albedo = Ice,
                        Solid = true,
                        Spin = (float)Range(2, 9),

                    });

                    _crystalCount++;

                }

            }

        }

    }

    private Puff FromPort(Vessel vessel, PortSlot port, double speed, double spread) {

        var stray = new double3(Range(-1, 1), Range(-1, 1), Range(-1, 1)) * spread;
        var velocity = vessel.Rotation * (double3.Normalize(port.Direction + stray) * speed);

        return new Puff {

            Vessel = vessel,
            Position = vessel.Rotation * (port.Position - vessel.Mass.CenterOfMass) + velocity * (_random.NextDouble() * 0.016),
            Velocity = velocity,
            Vented = true,
            Seed = (float)_random.NextDouble(),

        };

    }

    // A crystal flashes when one of its faces turns the sun our way, and is all but gone in between.
    private void TumbleCrystals() {

        _spurtCount = 0;
        _crystalCount = 0;

        for (var i = 0; i < _count; i++) {

            ref var puff = ref _puffs[i];

            if (!puff.Vented) {

                continue;

            }

            if (!puff.Solid) {

                _spurtCount++;

                continue;

            }

            _crystalCount++;
            puff.Albedo = Ice * (0.25f + 180 * MathF.Pow(MathF.Abs(MathF.Sin(puff.Age * puff.Spin + puff.Seed * 40)), 60));

        }

    }

}
