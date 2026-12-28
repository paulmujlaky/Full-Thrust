using Brutal.ImGuiApi;
using Brutal.Numerics;
using FullThrust.Core.Diagnostics;
using FullThrust.Game.Rendering;

namespace FullThrust.Game.Debug;

public sealed class FrameTimingPanel : IDebugPanel {

    private const int PassesShown = 3;

    private readonly FrameStats _stats;
    private readonly FrameProfile _profile;
    private readonly Renderer _renderer;

    public FrameTimingPanel(FrameStats stats, FrameProfile profile, Renderer renderer) {

        _stats = stats;
        _profile = profile;
        _renderer = renderer;

    }

    public string Title => "Performance";

    public bool Visible { get; set; } = true;

    public void Draw() {

        ImGui.SetNextWindowPos(new float2(10, 30), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(340, 170), ImGuiCond.FirstUseEver);

        if (ImGui.Begin("Performance##panel"u8)) {

            var cpu = _profile.SimulationMs + _profile.UiMs + _profile.RenderMs - _renderer.WaitMs - _renderer.PresentMs;

            ImGui.Text($"{_stats.Fps:F0} FPS  CPU {cpu:F1} ms  GPU {_renderer.Profiler.FrameMs:F1} ms");
            ImGui.PlotLines("##frametimes"u8, _stats.History, _stats.HistoryOffset, ""u8, 0, 33.3f, new float2(-1, 30));

            DrawCostliestPasses();

            var vsync = _renderer.VSync;

            if (ImGui.Checkbox("VSync"u8, ref vsync)) {

                _renderer.VSync = vsync;

            }

            var kept = _renderer.Shadows.KeepStill;

            if (ImGui.Checkbox("Keep still shadows"u8, ref kept)) {

                _renderer.Shadows.KeepStill = kept;

            }

        }

        ImGui.End();

    }

    private void DrawCostliestPasses() {

        var profiler = _renderer.Profiler;
        var count = Math.Min(_renderer.Passes.Count, GpuProfiler.MaxScopes);
        var ceiling = double.PositiveInfinity;

        for (var n = 0; n < PassesShown; n++) {

            var costliest = -1;

            for (var i = 0; i < count; i++) {

                var ms = profiler.ScopeMs(i);

                if (ms < ceiling && (costliest < 0 || ms > profiler.ScopeMs(costliest))) {

                    costliest = i;

                }

            }

            if (costliest < 0) {

                return;

            }

            ceiling = profiler.ScopeMs(costliest);

            ImGui.TextDisabled($"{_renderer.Passes[costliest].Name} {ceiling:F2} ms");

        }

    }

}

public sealed class FrameProfile {

    public float SimulationMs;
    public float UiMs;
    public float RenderMs;

    public long SimulationBytes;
    public long UiBytes;
    public long RenderBytes;

    public void Accumulate(long simulationBytes, long uiBytes, long renderBytes) {

        SimulationBytes += simulationBytes;
        UiBytes += uiBytes;
        RenderBytes += renderBytes;

    }

    // Milliseconds summed over measured frames: the render share excludes waits on the GPU, counted apart.
    public double SimulationSum;
    public double UiSum;
    public double RecordSum;
    public double WaitSum;
    public double PresentSum;
    public int Measured;

    public void Measure(double waitMs, double presentMs) {

        SimulationSum += SimulationMs;
        UiSum += UiMs;
        RecordSum += RenderMs - waitMs - presentMs;
        WaitSum += waitMs;
        PresentSum += presentMs;
        Measured++;

    }

    public void ResetAllocations() {

        SimulationBytes = 0;
        UiBytes = 0;
        RenderBytes = 0;

        SimulationSum = 0;
        UiSum = 0;
        RecordSum = 0;
        WaitSum = 0;
        PresentSum = 0;
        Measured = 0;

    }

}
