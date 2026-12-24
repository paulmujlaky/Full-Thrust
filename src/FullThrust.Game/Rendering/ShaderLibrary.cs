using System.Text;
using System.Text.RegularExpressions;
using Brutal.ShaderCApi;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Assets;

namespace FullThrust.Game.Rendering;

// Compiles shaders and builds pipelines through caches on disk, so only the first launch after a change compiles anything.
public sealed partial class ShaderLibrary : IDisposable {

    // Part of every key: raise it when the compiler or its options change.
    private const string Version = "1";

    private const string PipelineEntry = "pipelines";

    private readonly Device _device;
    private readonly Compiler _compiler;
    private readonly CompileOptions _options;
    private readonly string _root;

    private readonly Dictionary<string, string[]> _files = new(StringComparer.OrdinalIgnoreCase);

    private readonly string _pipelineKey;

    public unsafe ShaderLibrary(VulkanContext context, string root) {

        _device = context.Device;
        _root = root;
        _compiler = ShaderC.CreateCompiler();
        _options = ShaderC.CreateCompilerOptions();
        _options.SetTargetEnv(TargetEnv.Vulkan, (uint)EnvVersion.Vulkan_1_3);
        _options.SetOptimizationLevel(OptimizationLevel.Performance);

        // The driver checks the data's header itself and ignores what another driver left.
        var properties = context.PhysicalDevice.GetProperties();

        _pipelineKey = DerivedCache.Key(Version, context.DeviceName, properties.DriverVersion.ToString()!);

        var data = DerivedCache.Read(PipelineEntry, _pipelineKey) ?? [];

        fixed (byte* pData = data) {

            PipelineCache = _device.CreatePipelineCache(new VkPipelineCacheCreateInfo { InitialDataSize = (nuint)data.Length, InitialData = pData }, null);

        }

    }

    public VkPipelineCache PipelineCache { get; }

    public unsafe VkShaderModule Load(string fileName) {

        var path = Path.Combine(_root, fileName);
        var source = new StringBuilder();

        Preprocess(path, source, new HashSet<string>(StringComparer.OrdinalIgnoreCase));

        var text = source.ToString();
        var name = $"shaders/{fileName}";
        var key = DerivedCache.Key(Version, text);

        if (DerivedCache.Read(name, key) is { } cached) {

            return ShaderModuleExtensions.FromSpirv(_device, cached, null);

        }

        var kind = ShaderC.InferShaderKind(path);

        using var result = _compiler.Compile(Encoding.UTF8.GetBytes(text), kind, Encoding.UTF8.GetBytes(fileName + "\0"), "main"u8, _options);

        var spirv = new ReadOnlySpan<byte>(result.GetBytes(), (int)result.GetLength());

        DerivedCache.Write(name, key, spirv);

        return ShaderModuleExtensions.FromSpirv(_device, spirv, null);

    }

    // Resolves #include "file" relative to the including file; each file is pasted at most once.
    private void Preprocess(string path, StringBuilder output, HashSet<string> included) {

        var full = Path.GetFullPath(path);

        if (!included.Add(full)) {

            output.AppendLine();
            return;

        }

        if (!_files.TryGetValue(full, out var lines)) {

            _files[full] = lines = File.ReadAllLines(full);

        }

        var directory = Path.GetDirectoryName(full) ?? "";

        foreach (var line in lines) {

            var match = line.Contains("#include", StringComparison.Ordinal) ? IncludePattern().Match(line) : Match.Empty;

            if (match.Success) {

                Preprocess(Path.Combine(directory, match.Groups[1].Value), output, included);

            } else {

                output.AppendLine(line);

            }

        }

    }

    [GeneratedRegex("^\\s*#include\\s+\"([^\"]+)\"")]
    private static partial Regex IncludePattern();

    public void Dispose() {

        var data = new byte[(int)_device.GetPipelineCacheData_Count(PipelineCache)];

        _device.GetPipelineCacheData_Write(PipelineCache, data);

        DerivedCache.Write(PipelineEntry, _pipelineKey, data);

        _device.DestroyPipelineCache(PipelineCache, null);

        _options.Dispose();
        _compiler.Dispose();

    }

}
