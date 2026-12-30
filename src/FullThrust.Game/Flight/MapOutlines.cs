using System.Text.Json;
using Brutal.Numerics;

namespace FullThrust.Game.Flight;

// Coasts and borders of the world from Natural Earth, as lines of longitudes and latitudes in degrees.
public sealed class MapOutlines {

    public List<float2[]> Coasts { get; } = [];

    public List<float2[]> Borders { get; } = [];

    public static MapOutlines Load(string directory) {

        var outlines = new MapOutlines();

        foreach (var (file, lines) in new[] { ("coastline", outlines.Coasts), ("lakes", outlines.Coasts), ("admin_0_boundary_lines_land", outlines.Borders), ("admin_1_states_provinces_lines", outlines.Borders) }) {

            var path = Path.Combine(directory, $"ne_50m_{file}.geojson");

            if (!File.Exists(path)) {

                continue;

            }

            using var document = JsonDocument.Parse(File.ReadAllBytes(path));

            foreach (var feature in document.RootElement.GetProperty("features"u8).EnumerateArray()) {

                Read(feature.GetProperty("geometry"u8).GetProperty("coordinates"u8), lines);

            }

        }

        return outlines;

    }

    // Lines lie as deep in a shape's lists as its kind asks for.
    private static void Read(JsonElement list, List<float2[]> lines) {

        if (list[0][0].ValueKind == JsonValueKind.Array) {

            foreach (var part in list.EnumerateArray()) {

                Read(part, lines);

            }

            return;

        }

        lines.Add([.. list.EnumerateArray().Select(p => new float2(p[0].GetSingle(), p[1].GetSingle()))]);

    }

}
