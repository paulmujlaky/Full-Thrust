using FullThrust.TerrainBake;

// fetch, world, regions [name...], moon: what tools/fetch-terrain.sh runs, one after another.
var root = Directory.GetCurrentDirectory();

while (!File.Exists(Path.Combine(root, "FullThrust.slnx"))) {

    root = Path.GetDirectoryName(root) ?? throw new DirectoryNotFoundException("Run this inside the repository.");

}

var sources = Path.Combine(root, "external", "terrain");
var output = Path.Combine(root, "data", "terrain");

Directory.CreateDirectory(sources);
Directory.CreateDirectory(output);

switch (args.FirstOrDefault()) {

    case "fetch":

        new World(sources, output).Fetch();
        break;

    case "world":

        new World(sources, output).Bake();
        break;

    case "regions":

        new Regions(sources, output).Bake(args[1..]);
        break;

    case "moon":

        new Moon(sources, output).Bake();
        break;

    default:

        Console.Error.WriteLine("Say what to do: fetch, world, regions or moon.");
        return 1;

}

return 0;
