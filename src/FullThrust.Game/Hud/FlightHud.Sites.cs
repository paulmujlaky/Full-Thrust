using Brutal.GlfwApi;
using Brutal.Numerics;
using FullThrust.Core.Design;
using FullThrust.Core.Terrain;
using FullThrust.Game.Flight;
using FullThrust.Game.Rendering.Ui;

namespace FullThrust.Game.Hud;

// Where to launch from: the sites a rocket fits, beside a map of them.
public sealed partial class FlightHud {

    private const double SiteHeight = 78;
    private const double SiteWidth = 440;

    private const double MapLeft = 580;

    // Degrees of latitude the map covers at least, and how much wider it is than its sites lie apart.
    private const double LeastMap = 21;
    private const double MapMargin = 1.45;

    // Degrees of longitude from the chosen site that others are still shown at.
    private const double MapReach = 80;

    // How close two points of a line may come on the screen before one is left out.
    private const float MapDetail = 2.2f;

    private readonly record struct MapFrame(double Left, double Top, double Width, double Height, double Longitude, double Latitude, double Scale) {

        public double Right => Left + Width;

        public double Bottom => Top + Height;

        public float2 At(double longitude, double latitude) => new((float)(Left + Width / 2 + (longitude - Longitude) * Math.Cos(Latitude * Math.PI / 180) * Scale), (float)(Top + Height / 2 - (latitude - Latitude) * Scale));

    }

    private MapFrame _charted;
    private readonly List<float2[]> _coasts = [];
    private readonly List<float2[]> _borders = [];

    private void DrawSites() {

        PageTitle("Choose a launch site");

        var sites = Shed.Sites;
        var now = sites.ToList().FindIndex(s => s.Id == Shed.Mission.Site);
        var next = now + (Pressed(GlfwKey.Down) ? 1 : 0) - (Pressed(GlfwKey.Up) ? 1 : 0);
        var pointed = -1;

        // Closer together where there are many.
        var high = Math.Min(SiteHeight, (Bottom - ButtonHeight - 20 - RowsTop) / Math.Max(sites.Count, 1));

        for (var i = 0; i < sites.Count; i++) {

            var middle = RowsTop + (i + 0.5) * high;
            var over = Over(Edge - 24, middle - high / 2, SiteWidth, high);
            var glow = Ease("site", i, over || i == now ? 1 : 0);

            _ui.Text(Edge, middle - 4, 20, Named(sites[i].Name), UiColor.White.Fade(0.62 + 0.38 * glow));
            _ui.Text(Edge, middle + 19, 15, Named(sites[i].About), UiColor.White.Fade(0.45 + 0.25 * glow));
            _ui.Circle(Edge - 20, middle, 4 * Ease("site mark", i, i == now ? 1 : 0), UiColor.Accent);

            pointed = over ? i : pointed;
            next = Clicked(Edge - 24, middle - high / 2, SiteWidth, high) ? i : next;

        }

        next = DrawSiteMap(sites, now, pointed) ?? next;

        if (next != now && next >= 0 && next < sites.Count) {

            Shed.Choose(sites[next]);

        }

        if (GoBack()) {

            Leave(HangarPage.Rocket);

        } else if (Primary("Continue")) {

            Leave(HangarPage.Mission);

        }

    }

    // Sites of one place share a mark, which goes through them with every click. Returns the one that was clicked.
    private int? DrawSiteMap(IReadOnlyList<SiteChoice> sites, int now, int pointed) {

        var ground = _system.Root.TerrainData!.Sites;
        var spots = sites.Select(s => ground.Find(g => g.Name == s.Site)!).ToArray();
        var middle = spots[Math.Max(now, 0)].LongitudeDeg;

        // Only those on the same side of the world, or they would all be in a heap.
        bool Near(int i) => Math.Abs(spots[i].LongitudeDeg - middle) < MapReach;

        var frame = Framed([.. spots.Where((_, i) => Near(i))]);

        Chart(frame);

        foreach (var line in _borders) {

            _ui.Polyline(line, 1, UiColor.White.Fade(0.16));

        }

        foreach (var line in _coasts) {

            _ui.Polyline(line, 1.4, UiColor.White.Fade(0.55));

        }

        _ui.Frame(frame.Left, frame.Top, frame.Width, frame.Height, 8, 1.2, UiColor.White.Fade(0.22));

        int? clicked = null;

        foreach (var place in Enumerable.Range(0, sites.Count).Where(Near).GroupBy(i => sites[i].Place)) {

            var members = place.ToArray();
            var at = frame.At(members.Average(i => spots[i].LongitudeDeg), members.Average(i => spots[i].LatitudeDeg));
            var here = members.Contains(now);
            var side = at.X > frame.Left + frame.Width * 0.6 ? -1 : 1;
            var names = string.Join(", ", members.Select(i => sites[i].Name));
            var width = Math.Max(_ui.Measure(18, Named(place.Key)), _ui.Measure(15, Named(names))) + 46;
            var left = side > 0 ? at.X - 20 : at.X - width + 20;
            var over = Over(left, at.Y - 28, width, 56);
            var glow = Ease("place", members[0], over || here || members.Contains(pointed) ? 1 : 0);
            var lit = Ease("place lit", members[0], here ? 1 : 0);
            var align = side > 0 ? UiAlign.Left : UiAlign.Right;

            // Dark behind the words, or the lines of the map run through them.
            _ui.Rect(left, at.Y - 28, width, 56, UiColor.Black.Fade(0.6), 8);
            _ui.Circle(at.X, at.Y, 5.5, UiColor.White.Fade((0.7 + 0.3 * glow) * (1 - lit)));
            _ui.Circle(at.X, at.Y, 5.5, UiColor.Accent.Fade(lit));
            _ui.Ring(at.X, at.Y, 8 + 3 * glow, 1.6, (here ? UiColor.Accent : UiColor.White).Fade(0.8 * glow));
            _ui.Text(at.X + side * 22, at.Y - 3, 18, Named(place.Key), UiColor.White.Fade(0.7 + 0.3 * glow), align);
            _ui.Text(at.X + side * 22, at.Y + 17, 15, Named(names), UiColor.White.Fade(0.45 + 0.25 * glow), align);

            if (Clicked(left, at.Y - 28, width, 56)) {

                clicked = members[(Array.IndexOf(members, now) + 1) % members.Length];

            }

        }

        return clicked;

    }

    private MapFrame Framed(SiteData[] spots) {

        var (west, east) = (spots.Min(s => s.LongitudeDeg), spots.Max(s => s.LongitudeDeg));
        var (south, north) = (spots.Min(s => s.LatitudeDeg), spots.Max(s => s.LatitudeDeg));
        var (width, height) = (_ui.Width - Edge - MapLeft, Bottom - ButtonHeight - 36 - (RowsTop - 60));
        var latitude = (south + north) / 2;
        var scale = Math.Min(height / Math.Max((north - south) * MapMargin, LeastMap), width / Math.Max((east - west) * MapMargin * Math.Cos(latitude * Math.PI / 180), 1));

        return new MapFrame(MapLeft, RowsTop - 60, width, height, (west + east) / 2, latitude, scale);

    }

    // What of the outlines lies within the frame, laid out once for as long as that stays.
    private void Chart(in MapFrame frame) {

        if (frame == _charted || !Shed.Outlines.IsCompletedSuccessfully) {

            return;

        }

        _charted = frame;
        Lay(Shed.Outlines.Result.Coasts, _coasts, frame);
        Lay(Shed.Outlines.Result.Borders, _borders, frame);

    }

    private static void Lay(List<float2[]> lines, List<float2[]> laid, in MapFrame frame) {

        var run = new List<float2>();

        laid.Clear();

        foreach (var line in lines) {

            var last = frame.At(line[0].X, line[0].Y);

            for (var i = 1; i < line.Length; i++) {

                var point = frame.At(line[i].X, line[i].Y);

                if (i < line.Length - 1 && (point - last).Length() < MapDetail) {

                    continue;

                }

                if (Cut(last, point, frame) is var (from, to)) {

                    if (run.Count == 0 || (run[^1] - from).Length() > 0.01f) {

                        Finish();
                        run.Add(from);

                    }

                    run.Add(to);

                }

                last = point;

            }

            Finish();

        }

        void Finish() {

            if (run.Count > 1) {

                laid.Add([.. run]);

            }

            run.Clear();

        }

    }

    // The part of a line that lies within the frame.
    private static (float2 From, float2 To)? Cut(float2 a, float2 b, in MapFrame frame) {

        var (from, to) = (0f, 1f);
        var way = b - a;

        foreach (var (rate, room) in (ReadOnlySpan<(float, float)>)[(-way.X, a.X - (float)frame.Left), (way.X, (float)frame.Right - a.X), (-way.Y, a.Y - (float)frame.Top), (way.Y, (float)frame.Bottom - a.Y)]) {

            if (rate == 0) {

                if (room < 0) {

                    return null;

                }

                continue;

            }

            if (rate < 0) {

                from = MathF.Max(from, room / rate);

            } else {

                to = MathF.Min(to, room / rate);

            }

        }

        return from < to ? (a + way * from, a + way * to) : null;

    }

}
