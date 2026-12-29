using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Core.Rendering;

namespace FullThrust.Game.Rendering.Ocean;

// Two square maps of the sea floor centred under the camera in the wave plane, sampled from the terrain off the render thread, so waves shoal, sheltered water stays calm and surf finds the beach. Each has three layers: the bed (its depth, how open the water lies to the swell, carried onto the land beside it so a shore never blends toward enclosed, signed metres offshore and exposure to the swell, none where land shelters the water), how the swell's trains reach it, and the way they run (ShoreSwell).
public sealed class OceanBathymetry : IDisposable {

    public const int Side = 512;
    public const int Maps = 2;

    // Layer groups of the image, one layer a map in each: the bed, the swell and how it lies; must match ShoreSwellLayer and ShoreLieLayer in swash.glsl.
    private const int Groups = 3;
    private const int SwellGroup = 1;
    private const int LieGroup = 2;

    // The turns a map's phases leave out reach the shaders wrapped to this many; must match ShoreTurnWrap in swash.glsl.
    private const int TurnWrap = 1024;

    // Sides of the near and far maps in metres.
    public static ReadOnlySpan<double> Extents => [4096.0, 65536.0];

    // Metres past which offshore distances stop counting.
    private const double OffshoreCap = 2000;

    // Metres of open water a shore must see to receive swell, and the finest grid that is looked along.
    private const double OpenReach = 4000;
    private const double OpennessTexel = 64;

    // Metres through the water within which a shore must find the open sea's depth to feel its swell: gentle shelves stay shallow for kilometres. At most OpenReach, which the coarse grid reaches past the map.
    private const double ExposureReach = 4000;

    private const int TexelBytes = 8;

    // Camera heights, in map sides, above which a map is no longer rebuilt as the camera moves.
    private const double KeepAltitude = 2;

    // A near map fades into its successor in this many steps this many milliseconds apart; from above the ceiling a crest's shift is too small to see.
    private const int FadeSteps = 16;
    private const int FadeStep = 100;
    private const double FadeCeiling = 1500;

    // Each train's turn from the wind, as the open sea brings them in: the long one is its swell, the short one runs with the waves of the wind.
    private static readonly double[] Veers = [OceanWaves.Swell(0).Heading, 0];

    // Builds share the cores with terrain streaming and the render thread rather than taking all of them.
    private static readonly ParallelOptions BuildThreads = new() { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };

    private readonly DeviceEx _device;
    private readonly ImageEx _image;
    private readonly ImageViewEx _view;
    private readonly BufferEx _staging;
    private readonly MappedMemory _stagingMapped;
    private readonly Map[] _maps = new Map[Maps];

    private bool _ready;

    // The near map's swell on its way from one map to the next, null for none.
    private SwellMap? _from;
    private SwellMap? _to;
    private int _step = FadeSteps;
    private long _stepped;
    private Task? _composing;
    private bool _composed;

    // Uploads so far, and the one that last copied the fade's staging region. Each waits for the frame FramesInFlight before it, so a region that many uploads old is free to write.
    private long _uploads = Renderer.FramesInFlight;
    private long _fadeCopied;

    private sealed class Map {

        public readonly ShoreSwell.Scratch Scratch = new(Side);

        public double2 Centre;
        public double3 Anchor;
        public double Heading;
        public SwellMap? Swell;
        public bool Valid;

        public Task<Built>? Building;
        public Built? Ready;
        public bool Uploading;
        public long Copied;

    }

    // A finished map, whose texels wait in the staging buffer; Fades where it takes over from another by and by.
    private sealed record Built(double2 Centre, double3 Anchor, double Heading, SwellMap? Swell, bool Fades);

    public OceanBathymetry(DeviceEx device) {

        _device = device;

        for (var i = 0; i < Maps; i++) {

            _maps[i] = new Map();

        }

        _image = device.CreateImage(new ImageEx.CreateInfo {

            Name = "OceanBathymetry",
            ImageType = VkImageType._2D,
            ImageFormat = VkFormat.R16G16B16A16SFloat,
            ImageExtent = new VkExtent3D { Width = Side, Height = Side, Depth = 1 },
            ImageMipLevels = 1,
            ImageArrayLayers = Maps * Groups,
            ImageSamples = VkSampleCountFlags._1Bit,
            ImageTiling = VkImageTiling.Optimal,
            ImageUsage = VkImageUsageFlags.SampledBit | VkImageUsageFlags.TransferDstBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.DeviceLocalBit,

        });

        _view = _image.CreateImageView(VkImageViewType._2DArray, _image.GetFullRange(VkImageAspectFlags.ColorBit), null);

        _staging = device.CreateBuffer(new BufferEx.CreateInfo {

            Name = "OceanBathymetryStaging",
            BufferSize = new ByteSize((nuint)(Side * Side * TexelBytes * (Maps * Groups + 1))),
            BufferUsage = VkBufferUsageFlags.TransferSrcBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,

        });

        _stagingMapped = _staging.Map();

    }

    public VkImageView View => _view.VkImageView;

    // A map's centre relative to the floating origin in plane metres, its side, and 0 unless it holds data about this anchor: then 1 and the whole turns each train's phases leave out.
    public float4 Window(int map, in OceanPlacement placement) {

        var m = _maps[map];

        if (!m.Valid || m.Anchor != placement.Anchor) {

            return default;

        }

        var turns = m.Swell is { } swell ? Wrap(swell.Base[0]) + TurnWrap * Wrap(swell.Base[1]) : 0;

        return new float4((float)(m.Centre.X - placement.OriginPlane.X), (float)(m.Centre.Y - placement.OriginPlane.Y), (float)Extents[map], 1 + turns);

    }

    private static int Wrap(int turns) => (turns % TurnWrap + TurnWrap) % TurnWrap;

    private Span<Half> Staged(int region) => _stagingMapped.AsSpan<Half>().Slice(region * Side * Side * 4, Side * Side * 4);

    // Whether the GPU has finished with what that upload copied.
    private bool Free(long copied) => _uploads - copied >= Renderer.FramesInFlight;

    // Starts rebuilding any map the camera has strayed an eighth of its side from, whose anchor has moved, or that bends a swell from another heading.
    public void Update(in OceanPlacement placement, double heading) {

        // The far map first: the near one takes its waves from it.
        for (var i = Maps - 1; i >= 0; i--) {

            var map = _maps[i];
            var extent = Extents[i];

            if (map.Building is not null || map.Ready is not null || map.Uploading || !Free(map.Copied)) {

                continue;

            }

            // From high up a map's texels shrink under a pixel and the swell it shapes is lost, so it keeps what it holds: at orbital speed rebuilds ran back to back on every core and the frame stuttered.
            if (map.Valid && placement.CameraAltitude > extent * KeepAltitude) {

                continue;

            }

            var moved = double2.Distance(map.Centre, placement.CameraPlane) > extent / 8;

            if (map.Valid && !moved && map.Anchor == placement.Anchor && map.Heading == heading) {

                continue;

            }

            // Snapped to whole texels, so a rebuilt map lands on the same grid and nothing shimmers.
            var texel = extent / Side;
            var centre = new double2(Math.Round(placement.CameraPlane.X / texel) * texel, Math.Round(placement.CameraPlane.Y / texel) * texel);
            var place = placement;
            var index = i;
            var far = i == 0 ? _maps[Maps - 1] : null;
            var outer = far?.Building;
            var around = far is { Valid: true } ? new Built(far.Centre, far.Anchor, far.Heading, far.Swell, false) : null;
            var previous = map.Valid && map.Anchor == placement.Anchor ? map.Swell : null;
            var fades = i == 0 && previous is not null && placement.CameraAltitude < FadeCeiling;

            map.Building = Task.Run(() => Build(index, place, heading, centre, outer, around, previous, fades));

        }

    }

    private async Task<Built> Build(int index, OceanPlacement place, double heading, double2 centre, Task<Built>? outer, Built? around, SwellMap? previous, bool fades) {

        var bed = Sample(index, place, centre, Extents[index]);

        if (outer is not null) {

            await ((Task)outer).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

            around = outer.IsCompletedSuccessfully ? outer.Result : null;

        }

        var incoming = around is not null && around.Anchor == place.Anchor && around.Heading == heading ? around.Swell : null;
        var swell = ShoreSwell.Solve(bed, heading, Veers, incoming, previous, _maps[index].Scratch);
        var turned = previous is not null && previous.Heading != heading;

        fades &= swell is not null;
        ShoreSwell.WriteSwell(fades && !turned ? previous : null, swell, fades ? 0 : 1, Staged(index * Groups + SwellGroup));
        ShoreSwell.WriteLie(bed, swell, Staged(index * Groups + LieGroup));

        return new Built(centre, place.Anchor, heading, swell, fades);

    }

    // Reads the terrain round a map's centre and stages its bed layer.
    private SwellBed Sample(int index, in OceanPlacement place, double2 centre, double extent) {

        var terrain = place.Body.Terrain;
        var anchor = place.Anchor;
        var east = place.East;
        var north = place.North;
        var texel = extent / Side;
        var height = new float[Side * Side];
        var sea = new float[Side * Side];
        var offshore = new float[Side * Side];
        var unsheltered = new float[Side * Side];

        Parallel.For(0, Side, BuildThreads, y => {

            for (var x = 0; x < Side; x++) {

                var plane = centre + new double2((x + 0.5 - Side * 0.5) * texel, (y + 0.5 - Side * 0.5) * texel);
                var direction = double3.Normalize(anchor + east * plane.X + north * plane.Y);
                var sample = terrain.Sample(direction, texel);

                height[y * Side + x] = (float)sample.Height;
                sea[y * Side + x] = sample.Ocean;
                unsheltered[y * Side + x] = 1 - sample.Shelter;

            }

        });

        OceanShore.Offshore(sea, height, Side, texel, OffshoreCap, offshore);
        SmoothOffshore(offshore, Side);
        StraightenCrests(offshore, Side);

        // Openness and exposure are read on a coarser grid reaching past the map, so water near its edge still finds the land enclosing it and the deep water beyond.
        var coarse = Math.Max(texel, OpennessTexel);
        var coarseSide = (int)Math.Ceiling((extent + 2 * OpenReach) / coarse);
        var mask = new float[coarseSide * coarseSide];
        var coarseDepth = new float[coarseSide * coarseSide];
        var openness = new float[coarseSide * coarseSide];
        var coarseExposure = new float[coarseSide * coarseSide];
        var open = new float[Side * Side];
        var exposure = new float[Side * Side];

        Parallel.For(0, coarseSide, BuildThreads, y => {

            for (var x = 0; x < coarseSide; x++) {

                var plane = centre + new double2((x + 0.5 - coarseSide * 0.5) * coarse, (y + 0.5 - coarseSide * 0.5) * coarse);
                var direction = double3.Normalize(anchor + east * plane.X + north * plane.Y);
                var sample = terrain.Sample(direction, coarse);

                // Coarse cover leaves stray land specks out at sea; a bed below sea level is water whatever the cover says.
                mask[y * coarseSide + x] = sample.Ocean >= 0.5 || sample.Height < -1 ? 1f : 0f;
                coarseDepth[y * coarseSide + x] = (float)Math.Max(-sample.Height, 0);

            }

        });

        OceanShore.Openness(mask, coarseSide, coarse, OpenReach, openness);
        OceanShore.Shelter(Side, texel, openness, coarseSide, coarse, open);

        OceanShore.Exposure(coarseDepth, mask, coarseSide, Math.Max((int)(ExposureReach / coarse), 2), coarseExposure);
        OceanShore.SpreadOntoLand(coarseExposure, mask, coarseSide);
        OceanShore.Resample(Side, texel, coarseExposure, coarseSide, coarse, exposure);

        var texels = Staged(index * Groups);
        var depth = new float[Side * Side];

        for (var i = 0; i < Side * Side; i++) {

            depth[i] = -height[i];
            texels[i * 4] = (Half)Math.Clamp(-height[i], -200f, 60000f);
            texels[i * 4 + 1] = (Half)open[i];
            texels[i * 4 + 2] = (Half)offshore[i];
            texels[i * 4 + 3] = (Half)(exposure[i] * open[i] * unsheltered[i]);

        }

        return new SwellBed(depth, offshore, Side, texel, centre);

    }

    // Separable Gaussian smoothing eliminates 8 m texel stair-stepping from offshore contours without shifting straight coastlines.
    private static void SmoothOffshore(float[] offshore, int side) {

        var temp = new float[side * side];

        for (var y = 0; y < side; y++) {

            var row = y * side;

            for (var x = 0; x < side; x++) {

                var x0 = Math.Max(x - 2, 0);
                var x1 = Math.Max(x - 1, 0);
                var x3 = Math.Min(x + 1, side - 1);
                var x4 = Math.Min(x + 2, side - 1);

                temp[row + x] = offshore[row + x0] * 0.0625f
                    + offshore[row + x1] * 0.25f
                    + offshore[row + x] * 0.375f
                    + offshore[row + x3] * 0.25f
                    + offshore[row + x4] * 0.0625f;

            }

        }

        for (var y = 0; y < side; y++) {

            var y0 = Math.Max(y - 2, 0) * side;
            var y1 = Math.Max(y - 1, 0) * side;
            var y2 = y * side;
            var y3 = Math.Min(y + 1, side - 1) * side;
            var y4 = Math.Min(y + 2, side - 1) * side;

            for (var x = 0; x < side; x++) {

                offshore[y2 + x] = temp[y0 + x] * 0.0625f
                    + temp[y1 + x] * 0.25f
                    + temp[y2 + x] * 0.375f
                    + temp[y3 + x] * 0.25f
                    + temp[y4 + x] * 0.0625f;

            }

        }

    }

    // Waves bend round a coast too slowly to follow its every notch: away from the waterline, distances keep only the broad shape of the shore.
    private static void StraightenCrests(float[] offshore, int side) {

        const int Passes = 12;
        const float From = 10;
        const float Whole = 60;

        var broad = (float[])offshore.Clone();

        for (var i = 0; i < Passes; i++) {

            SmoothOffshore(broad, side);

        }

        for (var i = 0; i < offshore.Length; i++) {

            offshore[i] += (broad[i] - offshore[i]) * Math.Clamp((offshore[i] - From) / (Whole - From), 0, 1);

        }

    }

    // Takes over maps that have finished building, before the frame uniforms tell shaders where they lie; Upload copies them in the same frame.
    public void Accept() {

        if (_composing is { IsCompleted: true }) {

            _composed = _composing.IsCompletedSuccessfully;
            _composing = null;

        }

        for (var i = 0; i < Maps; i++) {

            var map = _maps[i];

            if (map.Building is { IsCompleted: true } building) {

                map.Building = null;
                map.Ready = building.IsCompletedSuccessfully ? building.Result : null;

            }

            if (map.Ready is not { } ready || (i == 0 && !MakesWay(map, ready))) {

                continue;

            }

            map.Ready = null;
            map.Centre = ready.Centre;
            map.Anchor = ready.Anchor;
            map.Heading = ready.Heading;
            map.Swell = ready.Swell;
            map.Valid = true;
            map.Uploading = true;

        }

    }

    // Whether the near map may give way to its successor now, and starts the fade between them: under a swell from elsewhere its waves sink away first.
    private bool MakesWay(Map map, Built ready) {

        if (_composing is not null || _composed) {

            return false;

        }

        if (!ready.Fades) {

            _step = FadeSteps;

            return true;

        }

        var turned = map.Heading != ready.Heading;

        if (turned && (_to is not null || _from != map.Swell)) {

            Fade(map.Swell, null);

            return false;

        }

        if (turned && _step < FadeSteps) {

            return false;

        }

        Fade(turned ? null : map.Swell, ready.Swell);

        return true;

    }

    private void Fade(SwellMap? from, SwellMap? to) {

        _from = from;
        _to = to;
        _step = 0;
        _stepped = Environment.TickCount64;

    }

    // Works out the fade's next step off the render thread.
    private void Compose() {

        if (_step >= FadeSteps || _composing is not null || _composed || !Free(_fadeCopied) || Environment.TickCount64 - _stepped < FadeStep) {

            return;

        }

        var from = _from;
        var to = _to;
        var share = (_step + 1f) / FadeSteps;

        _stepped = Environment.TickCount64;
        _composing = Task.Run(() => ShoreSwell.WriteSwell(from, to, share, Staged(Maps * Groups)));

    }

    // Clears the maps on first use, then copies in any that have finished building.
    public void Upload(CommandBuffer cmd) {

        _uploads++;

        if (!_ready) {

            Transition(cmd, VkImageLayout.Undefined, VkImageLayout.TransferDstOptimal, VkAccessFlags.None, VkAccessFlags.TransferWriteBit, VkPipelineStageFlags.TopOfPipeBit, VkPipelineStageFlags.TransferBit);
            unsafe {

                var clear = new VkClearColorValue();

                cmd.ClearColorImage(_image.VkImage, VkImageLayout.TransferDstOptimal, &clear, [_image.GetFullRange(VkImageAspectFlags.ColorBit)]);

            }
            Transition(cmd, VkImageLayout.TransferDstOptimal, VkImageLayout.ShaderReadOnlyOptimal, VkAccessFlags.TransferWriteBit, VkAccessFlags.ShaderReadBit, VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.VertexShaderBit | VkPipelineStageFlags.FragmentShaderBit);

            _ready = true;

        }

        for (var i = 0; i < Maps; i++) {

            var map = _maps[i];

            if (!map.Uploading) {

                continue;

            }

            map.Uploading = false;
            map.Copied = _uploads;
            Copy(cmd, i * Groups, i, Groups);

        }

        if (_composed) {

            _composed = false;
            _fadeCopied = _uploads;
            _step++;
            Copy(cmd, Maps * Groups, SwellGroup * Maps, 1);

        }

        Compose();

    }

    // Copies staged regions from first on into layer and those of the same map in the groups after it.
    private void Copy(CommandBuffer cmd, int first, int layer, int regions) {

        Transition(cmd, VkImageLayout.ShaderReadOnlyOptimal, VkImageLayout.TransferDstOptimal, VkAccessFlags.ShaderReadBit, VkAccessFlags.TransferWriteBit, VkPipelineStageFlags.VertexShaderBit | VkPipelineStageFlags.FragmentShaderBit, VkPipelineStageFlags.TransferBit);

        for (var i = 0; i < regions; i++) {

            cmd.CopyBufferToImage(_staging.VkBuffer, _image.VkImage, VkImageLayout.TransferDstOptimal, [new VkBufferImageCopy {

                BufferOffset = new ByteSize64((ulong)((first + i) * Side * Side * TexelBytes)),
                ImageSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, MipLevel = 0, BaseArrayLayer = layer + i * Maps, LayerCount = 1 },
                ImageExtent = new VkExtent3D { Width = Side, Height = Side, Depth = 1 },

            }]);

        }

        Transition(cmd, VkImageLayout.TransferDstOptimal, VkImageLayout.ShaderReadOnlyOptimal, VkAccessFlags.TransferWriteBit, VkAccessFlags.ShaderReadBit, VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.VertexShaderBit | VkPipelineStageFlags.FragmentShaderBit);

    }

    private void Transition(CommandBuffer cmd, VkImageLayout from, VkImageLayout to, VkAccessFlags srcAccess, VkAccessFlags dstAccess, VkPipelineStageFlags srcStage, VkPipelineStageFlags dstStage) {

        cmd.PipelineBarrier(srcStage, dstStage, VkDependencyFlags.None, [], [], [

            new VkImageMemoryBarrier {

                SrcAccessMask = srcAccess,
                DstAccessMask = dstAccess,
                OldLayout = from,
                NewLayout = to,
                SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                Image = _image.VkImage,
                SubresourceRange = _image.GetFullRange(VkImageAspectFlags.ColorBit),

            },

        ]);

    }

    public void Dispose() {

        foreach (var map in _maps) {

            map.Building?.Wait();

        }

        _composing?.Wait();

        _stagingMapped.Dispose();
        _staging.Dispose();
        _view.Dispose();
        _image.Dispose();

    }

}
