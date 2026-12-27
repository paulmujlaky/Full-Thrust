using Brutal.Numerics;
using FullThrust.Core.Audio;
using FullThrust.Core.Flight;
using FullThrust.Core.Vehicles;

namespace FullThrust.Game.Audio;

// The smaller sounds of the vessel in focus, and what of it goes through the hull to an ear that rides along.
public sealed partial class AudioSystem {

    // Decibels that riding beside the hull hears less of it than riding on it.
    private const double HullAside = 14;

    // The hull's rumble is given for this thrust, and for an ear beside it.
    private const double RumbleThrust = 1e6;
    private const double RumbleAboard = 20;

    // Newtons a kilogram and pascals of airstream that shake a hull as much as the bank says.
    private const double RattleLoad = 28;
    private const double RattlePressure = 20_000;

    // Watts a square metre of a glowing entry.
    private const double PlasmaFlux = 4e5;

    // How far the thrusters open for a puff to be heard, and seconds between two.
    private const double PuffOpen = 0.25;
    private const double PuffGap = 0.12;

    private Loop _rumble = null!;
    private Loop _rattleLow = null!;
    private Loop _rattleHigh = null!;
    private Loop _plasma = null!;
    private Loop _thruster = null!;
    private Loop _vent = null!;
    private Loop _servo = null!;
    private Loop _canopy = null!;
    private Loop _tyres = null!;

    private (Sound Rumble, Sound RattleLow, Sound RattleHigh, Sound Plasma, Sound Thruster, Sound Puff, Sound Vent, Sound Servo, Sound Canopy, Sound Tyres) _ride;

    // Metres a second at which tyres are as loud as the bank says.
    private const double RollSpeed = 80;

    private double _steering;
    private double _puffed;

    private void MakeRide(SoundLibrary library) {

        _ride = (library.Sound("hull-rumble"), library.Sound("rattle-low"), library.Sound("rattle-high"), library.Sound("plasma"), library.Sound("thruster"), library.Sound("thruster-puff"), library.Sound("vent"), library.Sound("servo"), library.Sound("canopy"), library.Sound("tyres"));

        _rumble = Hold(_ride.Rumble);
        _rattleLow = Hold(_ride.RattleLow);
        _rattleHigh = Hold(_ride.RattleHigh);
        _plasma = Hold(_ride.Plasma);
        _thruster = Hold(_ride.Thruster);
        _vent = Hold(_ride.Vent);
        _servo = Hold(_ride.Servo);
        _canopy = Hold(_ride.Canopy);
        _tyres = Hold(_ride.Tyres);

    }

    private Loop Hold(Sound sound) => _mixer.Loop(sound.Clips.FirstOrDefault());

    private void UpdateRide() {

        if (_session.Simulation.Focus is not { } vessel || vessel.Environment.Body != _body.Index) {

            return;

        }

        Shake(vessel);
        Glow(vessel);
        Puff(vessel);
        Move(vessel);

    }

    // Thrust and airstream felt in the structure. It needs no air, so this is what is left of the engines out in space.
    private void Shake(Vessel vessel) {

        if (vessel != _ridden || vessel.Situation == VesselSituation.Rails) {

            return;

        }

        if (vessel.Thrust > 0) {

            _rumble.Play(new Arrival { Level = _ride.Rumble.Level + 10 * Math.Log10(vessel.Thrust / RumbleThrust) + (_aboard ? RumbleAboard : 0), Width = 1, Inside = _aboard, Treble = 0.6 });

        }

        if (!_aboard || vessel.Situation != VesselSituation.Flying) {

            return;

        }

        var shaking = Math.Max(vessel.Thrust > 0 ? vessel.Load / RattleLoad : 0, vessel.Environment.DynamicPressure / RattlePressure);

        if (shaking > 0.05) {

            _rattleLow.Play(new Arrival { Level = _ride.RattleLow.Level + Acoustics.Decibels(shaking), Width = 1, Inside = true });

        }

        if (shaking > 0.8) {

            _rattleHigh.Play(new Arrival { Level = _ride.RattleHigh.Level + Acoustics.Decibels((shaking - 0.8) * 2), Width = 1, Inside = true });

        }

    }

    // The fire of an entry is let be heard where the air is too thin to carry it.
    private void Glow(Vessel vessel) {

        if (vessel != _ridden || vessel.HeatFlux < PlasmaFlux * 0.1) {

            return;

        }

        var way = ToBody(vessel.CenterOfMass) - _ear;

        _plasma.Play(new Arrival { Level = _ride.Plasma.Level + Acoustics.Decibels(vessel.HeatFlux / PlasmaFlux) + Acoustics.Spread(way.Length(), 10), Way = ToWorldWay(way), Width = 0.6 });

    }

    // Cold gas from the thrusters, and propellant let off.
    private void Puff(Vessel vessel) {

        var steering = 0.0;
        var venting = 0.0;
        var ports = vessel.Vehicle.Ports;

        for (var p = 0; p < ports.Length; p++) {

            var level = vessel.Valves[p].Level;

            if (ports[p].Kind is PortKind.Steer or PortKind.Brake) {

                steering = Math.Max(steering, level);

            } else {

                venting = Math.Max(venting, level);

            }

        }

        if (steering > PuffOpen && _steering <= PuffOpen && _time - _puffed > PuffGap) {

            _puffed = _time;
            _mixer.Shoot(_ride.Puff, OffHull(vessel, _ride.Puff.Level + Acoustics.Decibels(steering)));

        }

        _steering = steering;

        if (steering > 0.02) {

            _thruster.Play(OffHull(vessel, _ride.Thruster.Level + Acoustics.Decibels(steering)));

        }

        if (venting > 0.02) {

            _vent.Play(OffHull(vessel, _ride.Vent.Level + Acoustics.Decibels(venting)));

        }

    }

    private void Move(Vessel vessel) {

        var moving = false;

        for (var g = 0; g < vessel.GroupFraction.Length; g++) {

            moving |= Math.Abs(vessel.GroupTarget[g] - vessel.GroupFraction[g]) > 1e-3;

        }

        if (moving) {

            _servo.Play(OffHull(vessel, _ride.Servo.Level));

        }

        if (vessel.WheelsDown > 0 && vessel.Environment.AirSpeed > 1) {

            var speed = vessel.Environment.AirSpeed / RollSpeed;

            _tyres.Play(OffHull(vessel, _ride.Tyres.Level + 1.5 * Acoustics.Decibels(speed)) with { Pitch = Math.Clamp(0.6 + 0.4 * speed, 0.6, 1.2) });

        }

        if (Parachutes.Hanging(vessel)) {

            _canopy.Play(OffHull(vessel, _ride.Canopy.Level + Acoustics.Decibels(vessel.Environment.AirSpeed / 10)));

        }

    }

    // By whichever way more of it comes: through the air, or for an ear that rides along through the hull.
    private Arrival OffHull(Vessel vessel, double level) {

        var arrival = From(level + Acoustics.Thinness(vessel.Environment.Air.Density), ToBody(vessel.CenterOfMass), 5);
        var hull = level + ThroughHull - (_aboard ? 0 : HullAside);

        return vessel == _ridden && hull > arrival.Level ? new Arrival { Level = hull, Treble = 0.3, Width = 1, Inside = _aboard } : arrival;

    }

}
