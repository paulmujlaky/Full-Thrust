namespace FullThrust.Core.Flight;

// The pad's water: what each of its systems throws, what runs off, how far it has spread, and how much of an exhaust it can boil.
public sealed partial class LaunchPad {

    // Seconds for the pad to soak through, to drain once the water stops, and to dry out.
    private const double SoakTime = 6;
    private const double DrainTime = 22;
    private const double DryTime = 900;

    // Metres from the mount that runoff reaches in the end, and the seconds of full flow that take it most of the way.
    private const double FarthestRunoff = 115;
    private const double SpreadTime = 24;

    // Seconds of full thrust that boil a film of water off.
    private const double BoilTime = 3.5;

    // Water needed to take up nearly all the heat of a full exhaust, as a share of the whole flow.
    private const double QuenchFlow = 0.38;

    private double[] _flows = [];

    // Seconds of full flow that have run out over the pad since it was last dry.
    private double _poured;

    // Water still running off after the supply stops, 0 to 1.
    public double Runoff { get; private set; }

    public double Wetness { get; private set; }

    // Metres from the mount that the ground is wet to.
    public double Spread => FarthestRunoff * (1 - Math.Exp(-_poured / SpreadTime));

    // What one of the water systems throws now, 0 to 1: it follows its valve, and once that shuts it drains.
    public double Flow(int system) => _flows[system];

    // The whole supply, 0 to 1.
    public double Flow() {

        var sum = 0.0;

        for (var i = 0; i < _flows.Length; i++) {

            sum += _flows[i] * Data.Water[i].Share;

        }

        return sum;

    }

    // Share of a full exhaust's heat that goes into boiling the water it meets here.
    public double Boiling() => 1 - Math.Exp(-(Flow() + 0.25 * Runoff) / QuenchFlow);

    // Opens every system by the same share, or shuts them.
    public void Deluge(double share) {

        foreach (var system in Data.Water) {

            Set(Channel(system.Channel), share);

        }

    }

    private void RunWater(double deltaTime) {

        for (var i = 0; i < _flows.Length; i++) {

            var valve = Value(Channel(Data.Water[i].Channel));

            _flows[i] = valve >= _flows[i] ? valve : valve + (_flows[i] - valve) * Math.Exp(-deltaTime / Math.Max(Data.Water[i].Drain, 0.1));

        }

        var water = Flow();

        Runoff += (water - Runoff) * (1 - Math.Exp(-deltaTime / (water > Runoff ? SoakTime : DrainTime)));
        Wetness = Math.Clamp(Math.Max(Wetness - deltaTime / DryTime, Math.Min(Runoff * 1.5, 1)), 0, 1);
        _poured = Wetness > 0 ? _poured + Runoff * deltaTime : 0;

    }

    // Heat shed on the pad: what water does not take up scorches it.
    private void Boil(double share) => Runoff *= Math.Exp(-share / BoilTime);

}
