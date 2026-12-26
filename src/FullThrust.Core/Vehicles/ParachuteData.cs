namespace FullThrust.Core.Vehicles;

// A parachute packed into a part. Deploying its group throws it out, and stowing the group cuts it away.
public sealed class ParachuteData {

    public string Group { get; set; } = "";

    // Of the cloth, in square metres, and its drag coefficient on that.
    public double Area { get; set; }
    public double Drag { get; set; } = 0.8;

    // Share of its full drag that a line round the skirt holds it to, and for how many seconds after it is thrown.
    public double Reefed { get; set; } = 1;
    public double ReefSeconds { get; set; }

    // How many times its own width it moves through the air while it fills.
    public double Fill { get; set; } = 8;

    // Pascals of oncoming air that tear it.
    public double MostPressure { get; set; } = 10_000;

    // Where its riser is fixed, in the part's own frame, metres from there to the top of the canopy, and how much of that is riser.
    public double[] Anchor { get; set; } = [0, 0, 0];
    public double Lines { get; set; } = 20;
    public double RiserLength { get; set; } = 4;

    // Kilograms of cloth and lines.
    public double Mass { get; set; } = 40;

    // Relative to data/models: the canopy on its lines, from where they meet at y = 0, a metre tall and across, and the riser, a metre long.
    public string Canopy { get; set; } = "";
    public string Riser { get; set; } = "";

    // Metres across the cloth were it laid flat, and across the filled canopy.
    public double Flat => Math.Sqrt(4 * Area / Math.PI);
    public double Width => Flat * FilledShare;

    private const double FilledShare = 0.67;

}
