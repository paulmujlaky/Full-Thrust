using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Core.Space;

namespace FullThrust.Game.Rendering.Volumetrics;

// The cloud columns over the ground round the eye, for the volumetric march to look up: nested square grids, each twice as wide as the last. Their points stand still in the air the clouds drift with, so what falls between them does too: spread round the eye instead, they slid through the clouds with every move and reshaped them.
public sealed class CloudColumnMap : IDisposable {

    // Mirrors volumetric.glsl.
    public const int Levels = 9;
    public const int HeaderVectors = 3 + Levels;

    private const int GroupSize = 8;
    private const int Tiles = 4;

    // Metres across the finest grid.
    private const double Width = 38_400;

    // Share of a grid's width it serves out from the eye, and how far off its middle the eye may stray before it must be rebuilt: together half of it.
    private const double Reach = 0.4;
    private const double Stray = 0.1;

    // Share of its reach at which a grid starts giving way to the next: past it every lookup reads both.
    private const double Handover = 0.9;

    // Frames a grid's refresh is spread over.
    private const int Strips = 4;

    // Cosine of how far round the body the eye may go before the grids are laid out afresh under it, which their flat plane stretches away from.
    private const double Settled = 0.98;

    [StructLayout(LayoutKind.Sequential)]
    private struct ColumnPush {

        public float4 Params0;
        public float4 Params1;
        public float4 Params2;

        // w: the first row of the strip refreshed.
        public float4 Up;
        public float4 East;
        public float4 North;

        // xy: the grid's middle in the plane; z: metres between its points; w: which grid.
        public float4 Level;

    }

    private readonly DeviceEx _device;
    private readonly RenderTexture _texture;
    private readonly VkDescriptorSetLayout _layout;
    private readonly VkDescriptorPool _pool;
    private readonly VkDescriptorSet _set;
    private readonly ComputeKernel _kernel;

    private readonly int _size;

    // The plane the grids lie in touches the body here, in the frame that drifts with the clouds.
    private double3 _up;
    private double3 _east;
    private double3 _north;
    private double _radius;

    private readonly double2[] _middles = new double2[Levels];
    private readonly bool[] _built = new bool[Levels];
    private int _turn;
    private int _strip;

    public CloudColumnMap(DeviceEx device, ShaderLibrary shaders, VkDescriptorSetLayout frameLayout, VolumeNoise noise, int size) {

        _device = device;
        _size = size;
        _texture = new RenderTexture(device, "CloudColumns", VkFormat.R16G16B16A16SFloat, size * Tiles, size * Levels);

        // Bindings follow volumetric.glsl, whose column fields the kernel shares.
        _layout = Descriptors.CreateLayout(device, [

            Descriptors.Binding(1, VkDescriptorType.CombinedImageSampler, VkShaderStageFlags.ComputeBit),
            Descriptors.Binding(7, VkDescriptorType.StorageImage, VkShaderStageFlags.ComputeBit),

        ]);

        _pool = Descriptors.CreatePool(device, 1, [

            new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 1 },
            new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = 1 },

        ]);

        _set = Descriptors.Allocate(device, _pool, _layout);

        Descriptors.WriteImage(device, _set, 1, noise.Shape, noise.Sampler, VkImageLayout.General);
        Descriptors.WriteStorageImage(device, _set, 7, _texture.View);

        _kernel = new ComputeKernel(device, shaders, "cloud_columns.comp", frameLayout, _layout, ByteSize.Of<ColumnPush>());

    }

    public VkImageView View => _texture.View;

    public void Prepare(CommandBuffer cmd) => _texture.Prepare(cmd);

    private double Spacing(int level) => Width / _size * (1 << level);

    // Rebuilds the grids the eye has strayed from and a strip of one other a frame, as the weather in them changes slowly, or the whole of it when time is hurried; and says where they lie for the march.
    public void Update(in FrameContext frame, in VolumePrimitive layer, float4 camera, bool hurried, Span<float4> header) {

        var radius = (double)layer.Params0.W;
        var offset = new double3((double)camera.X - layer.Params0.X, (double)camera.Y - layer.Params0.Y, (double)camera.Z - layer.Params0.Z);
        var distance = offset.Length();
        var drifted = doubleQuat.Normalize(new doubleQuat(layer.Params3.X, layer.Params3.Y, layer.Params3.Z, layer.Params3.W));
        var eye = drifted * (offset / distance);

        if (radius != _radius || double3.Dot(eye, _up) < Settled) {

            _radius = radius;
            _up = eye;
            _east = double3.Normalize(double3.Cross(Math.Abs(eye.Y) < 0.99 ? double3.UnitY : double3.UnitX, eye));
            _north = double3.Cross(eye, _east);

            Array.Clear(_built);

        }

        var under = new double2(double3.Dot(eye, _east), double3.Dot(eye, _north)) * (2 * radius / (1 + double3.Dot(eye, _up)));
        var (first, last) = Needed(layer, distance);

        _strip = hurried ? 0 : (_strip + 1) % Strips;

        if (_strip == 0) {

            _turn = _turn < first || _turn >= last ? first : _turn + 1;

        }

        var cmd = frame.CommandBuffer;
        var groups = ComputeKernel.Groups(_size, GroupSize);

        Barriers.ShadersToCompute(cmd);

        for (var level = 0; level < Levels; level++) {

            // Out of use, its weather would be old by the time the eye comes back to it.
            if (level < first || level > last) {

                _built[level] = false;

                continue;

            }

            var off = under - _middles[level];
            var strayed = Math.Max(Math.Abs(off.X), Math.Abs(off.Y)) > Stray * Width * (1 << level);

            var moved = !_built[level] || strayed;

            if (!moved && level != _turn) {

                continue;

            }

            var spacing = Spacing(level);
            var whole = moved || hurried;
            var rows = whole ? groups : groups / Strips;

            if (moved) {

                _middles[level] = new double2(Math.Round(under.X / spacing), Math.Round(under.Y / spacing)) * spacing;
                _built[level] = true;

            }

            _kernel.Dispatch(cmd, frame.FrameSet, _set, new ColumnPush {

                Params0 = layer.Params0,
                Params1 = layer.Params1,
                Params2 = layer.Params2,

                Up = new float4(SpaceMath.ToFloat(_up), whole ? 0 : _strip * rows * GroupSize),
                East = new float4(SpaceMath.ToFloat(_east), 0),
                North = new float4(SpaceMath.ToFloat(_north), 0),

                Level = new float4((float)_middles[level].X, (float)_middles[level].Y, (float)spacing, level),

            }, groups, rows, 1);

        }

        Barriers.ComputeToShaders(cmd);

        // In render-local axes, which saves the march turning every point into the drifting frame.
        var back = new doubleQuat(-drifted.X, -drifted.Y, -drifted.Z, drifted.W);

        header[0] = new float4(SpaceMath.ToFloat(back * _up), (float)Spacing(0));
        header[1] = new float4(SpaceMath.ToFloat(back * _east), (float)(Reach * Width));
        header[2] = new float4(SpaceMath.ToFloat(back * _north), (float)Math.Log2(Handover));

        for (var level = 0; level < Levels; level++) {

            header[3 + level] = new float4((float)_middles[level].X, (float)_middles[level].Y, 0, 0);

        }

    }

    // The grids whose reach covers some of the layer in view, from its nearest point to past the horizon.
    private static (int First, int Last) Needed(in VolumePrimitive layer, double distance) {

        var inner = (double)layer.Params0.W;
        var outer = (double)layer.Params1.X + layer.Params2.X;

        var nearest = Math.Max(Math.Max(distance - outer, inner - distance), 0);
        var furthest = Math.Sqrt(Math.Max(distance * distance - inner * inner, 0)) + Math.Sqrt(outer * outer - inner * inner);

        return (LevelReaching(nearest), LevelReaching(furthest / Handover));

    }

    private static int LevelReaching(double distance) => Math.Clamp((int)Math.Ceiling(Math.Log2(Math.Max(distance / (Reach * Width), 1))), 0, Levels - 1);

    public void Dispose() {

        _kernel.Dispose();
        _texture.Dispose();

        _device.DestroyDescriptorPool(_pool, null);
        _device.DestroyDescriptorSetLayout(_layout, null);

    }

}
