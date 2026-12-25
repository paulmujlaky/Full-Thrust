using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight;

// What fills a tank above the liquid. Its weight is part of the stage's dry mass.
public struct GasState {

    public double Mass;

    public double Temperature;

    // Pascals at the start of this step.
    public double Pressure;

}

// One port in the hull: how far it is open, and the last two spurts that left it.
public struct ValveState {

    // 0 shut to 1 at full flow.
    public double Level;

    // Seconds since it last opened, and how many of those it stayed open.
    public double Age;
    public double Length;

    // The same for the time before that.
    public double LastAge;
    public double LastLength;

    // Seconds of thrust asked of it that it has yet to give.
    public double Owed;

    public void Run(double level, double deltaTime) {

        if (level > 0 && Level <= 0) {

            LastAge = Age;
            LastLength = Length;
            Age = 0;
            Length = 0;

        }

        Age += deltaTime;
        LastAge += deltaTime;
        Length += level > 0 ? deltaTime : 0;
        Level = level;

    }

}

// The gas over the propellant: engines keep it up, what boils off adds to it, thrusters and vents let it out.
public static class GasSystem {

    // Kelvin of the gas the engines send back, and of the walls it comes to rest against.
    private const double FeedTemperature = 270;
    private const double WallTemperature = 240;
    private const double WallSeconds = 900;

    // Kelvin that a hard entry adds to the walls, and the power of the air on each square metre that does it.
    private const double EntryWarmth = 260;
    private const double EntryPower = 1.5e7;

    // Most of what the engines burn that they can send back as gas.
    private const double FeedShare = 0.03;

    // How many times the thrusters' pressure a bottle is filled to.
    private const double BottleRatio = 40;

    // Room over the liquid in a full tank, as a share of it.
    private const double LeastRoom = 0.02;

    // Heat soaking through the skin in space, in W/m^2; the reserve tanks hang free inside the nose.
    private const double SkinHeat = 400;
    private const double ReserveHeat = 8;

    // A full tank wets all of its skin down to this share left.
    private const double WetShare = 0.05;

    // Pressures over the engines' own at which a bleed opens and shuts, and how it goes on leaking as it seats.
    private const double BleedOpens = 1.02;
    private const double BleedShuts = 1.005;
    private const double LeakShare = 0.35;
    private const double LeakSeconds = 8;

    // Steps longer than this are warp, over which a bleed opens and shuts unseen.
    private const double LongStep = 1;

    // Time to dump a full tank at full pressure. The last of it comes slower, mixed with gas, and boiling keeps some push on it to the end.
    private const double DumpSeconds = 320;
    private const double LastShare = 0.04;
    private const double SlowestDump = 0.25;
    private const double LeastPush = 0.6;

    public static double SetPressure(Vessel vessel, int stage) => vessel.Vehicle.Stages[stage].Data.Rcs?.Pressure ?? 0;

    // Pressurised as it leaves the pad.
    public static void Fill(Vessel vessel) {

        for (var t = 0; t < vessel.Gas.Length; t++) {

            var tank = vessel.Vehicle.Tanks[t];
            var pressure = vessel.Stages[tank.Stage] ? SetPressure(vessel, tank.Stage) : 0;

            vessel.Gas[t] = new GasState { Mass = tank.Bottle ? tank.Capacity : MassAt(tank, pressure, vessel.Tanks[t], WallTemperature), Temperature = WallTemperature, Pressure = pressure };

        }

    }

    // Works for any length of step, as warp takes long ones.
    public static void Update(Vessel vessel, double deltaTime) {

        if (vessel.Situation == VesselSituation.Held && !vessel.Flown) {

            Fill(vessel);

            return;

        }

        var wall = WallTemperature + EntryWarmth * Math.Min(vessel.Environment.DynamicPressure * vessel.Environment.AirSpeed / EntryPower, 1);

        for (var t = 0; t < vessel.Gas.Length; t++) {

            var tank = vessel.Vehicle.Tanks[t];
            var pressure = vessel.Stages[tank.Stage] ? SetPressure(vessel, tank.Stage) : 0;

            if (pressure <= 0) {

                continue;

            }

            ref var gas = ref vessel.Gas[t];

            // A regulator holds the thrusters' feed steady until the bottle is nearly empty.
            if (tank.Bottle) {

                gas.Temperature += (WallTemperature - gas.Temperature) * (1 - Math.Exp(-deltaTime / WallSeconds));
                gas.Pressure = pressure * Math.Min(gas.Mass / tank.Capacity * BottleRatio, 1);

                continue;

            }

            gas.Temperature += ((tank.Reserve ? WallTemperature : wall) - gas.Temperature) * (1 - Math.Exp(-deltaTime / WallSeconds));

            var feed = Burned(vessel, tank) * FeedShare * deltaTime;

            if (feed > 0) {

                var added = Math.Min(feed, Math.Max(MassAt(tank, pressure, vessel.Tanks[t], gas.Temperature) - gas.Mass, 0));

                gas.Temperature = (gas.Temperature * gas.Mass + FeedTemperature * added) / Math.Max(gas.Mass + added, 1e-6);
                gas.Mass += added;

            } else if (vessel.Thrust <= 0) {

                var skin = Math.Tau * tank.Radius * (tank.Top - tank.Bottom) * Math.Min(vessel.Tanks[t] / (tank.Capacity * WetShare), 1);

                gas.Mass += (tank.Reserve ? ReserveHeat : SkinHeat) * skin / tank.Contents.BoilingHeat * deltaTime;

            }

            // Nothing holds more than its bleeds let it.
            if (deltaTime > LongStep || !HasBleed(vessel.Vehicle, t)) {

                var most = MassAt(tank, pressure, vessel.Tanks[t], gas.Temperature);

                gas.Mass = gas.Mass > most * BleedOpens ? most * BleedShuts : gas.Mass;

            }

            gas.Pressure = gas.Mass * tank.Contents.GasConstant * gas.Temperature / Room(tank, vessel.Tanks[t]);

        }

        Bleed(vessel, deltaTime);

    }

    private static void Bleed(Vessel vessel, double deltaTime) {

        var ports = vessel.Vehicle.Ports;

        for (var p = 0; p < ports.Length; p++) {

            if (ports[p].Kind != PortKind.Bleed) {

                continue;

            }

            ref var valve = ref vessel.Valves[p];

            var over = vessel.Gas[ports[p].Tank].Pressure / Math.Max(SetPressure(vessel, ports[p].Stage), 1);
            var level = Math.Min(valve.Level, LeakShare) * Math.Exp(-deltaTime / LeakSeconds);

            if (!vessel.Stages[ports[p].Stage] || deltaTime > LongStep || level < 0.02 || over < 1) {

                level = 0;

            }

            if (vessel.Stages[ports[p].Stage] && deltaTime <= LongStep && over > (valve.Level > LeakShare ? BleedShuts : BleedOpens)) {

                level = 1;

            }

            valve.Run(level, deltaTime);
            Draw(vessel, ports[p].Tank, level * Flow(vessel, ports[p]) * deltaTime);

        }

    }

    // Throws the active stage's main tanks overboard through opposed vents, so it neither pushes nor turns. Reserves are kept; false once there is nothing left.
    public static bool Dump(Vessel vessel, double deltaTime) {

        var stage = vessel.Venting ? vessel.ActiveStage : -1;
        var left = false;

        for (var t = 0; t < vessel.Tanks.Length; t++) {

            var tank = vessel.Vehicle.Tanks[t];
            var share = 0.0;

            if (tank.Stage == stage && !tank.Reserve && vessel.Tanks[t] > 0) {

                share = Math.Sqrt(Math.Clamp(vessel.Gas[t].Pressure / Math.Max(SetPressure(vessel, stage), 1), LeastPush, 1)) * Math.Clamp(vessel.Tanks[t] / (tank.Capacity * LastShare), SlowestDump, 1);
                vessel.Tanks[t] = Math.Max(0, vessel.Tanks[t] - tank.Capacity / DumpSeconds * share * deltaTime);
                left |= vessel.Tanks[t] > 0;

            }

            for (var p = 0; p < vessel.Valves.Length; p++) {

                if (vessel.Vehicle.Ports[p].Kind == PortKind.Dump && vessel.Vehicle.Ports[p].Tank == t) {

                    vessel.Valves[p].Run(share, deltaTime);

                }

            }

        }

        return left;

    }

    // Takes gas out of a tank; what stays expands and cools.
    public static void Draw(Vessel vessel, int tank, double mass) {

        ref var gas = ref vessel.Gas[tank];

        if (mass <= 0 || gas.Mass <= 0) {

            return;

        }

        var kept = Math.Max(1 - mass / gas.Mass, 0);

        gas.Mass *= kept;
        gas.Temperature = Math.Max(gas.Temperature * Math.Pow(kept, vessel.Vehicle.Tanks[tank].Contents.HeatRatio - 1), 60);

    }

    // Kilograms a second through an open port, which chokes at its throat.
    public static double Flow(Vessel vessel, PortSlot port) {

        var gas = vessel.Gas[port.Tank];
        var contents = vessel.Vehicle.Tanks[port.Tank].Contents;
        var ratio = contents.HeatRatio;

        return gas.Temperature <= 0 ? 0 : gas.Pressure * port.Area * Math.Sqrt(ratio / (contents.GasConstant * gas.Temperature)) * Math.Pow(2 / (ratio + 1), (ratio + 1) / (2 * (ratio - 1)));

    }

    // Cubic metres over the liquid.
    private static double Room(TankDefinition tank, double liquid) => (tank.Capacity * (1 + LeastRoom) - liquid) / tank.Contents.Density;

    private static double MassAt(TankDefinition tank, double pressure, double liquid, double temperature) => pressure * Room(tank, liquid) / (tank.Contents.GasConstant * Math.Max(temperature, 1));

    private static bool HasBleed(VehicleDefinition vehicle, int tank) {

        foreach (var port in vehicle.Ports) {

            if (port.Kind == PortKind.Bleed && port.Tank == tank) {

                return true;

            }

        }

        return false;

    }

    // Kilograms a second of a tank's propellant that its stage's engines burn.
    private static double Burned(Vessel vessel, TankDefinition tank) {

        var total = 0.0;

        foreach (var e in vessel.Vehicle.Stages[tank.Stage].Engines) {

            var engine = vessel.Vehicle.Engines[e].Engine;
            var share = tank.Propellant == engine.Data.Oxidizer ? engine.OxidizerShare : tank.Propellant == engine.Data.Fuel ? 1 - engine.OxidizerShare : 0;

            total += vessel.Engines[e].Thrust / engine.Data.ThrustVacuum * engine.MassFlow * share;

        }

        return total;

    }

}
