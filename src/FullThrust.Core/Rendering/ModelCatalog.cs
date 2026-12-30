using System.Security.Cryptography;
using System.Text.Json;
using Brutal.Numerics;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Rendering;

public enum ModelFit {

    // Use the model's own units and origin.
    None,

    // Largest uniform scale that fits the box, centred.
    Uniform,

    // Independent per-axis scale so the bounds match the box exactly, centred.
    Stretch,

    // Uniform scale matching the box height (Y), centred.
    Length,

}

// A model file plus how to place it in its owner's space (Y up, metres). File paths are relative to data/models; a hull has no file but the pieces it is put together from.
public sealed class ModelDefinition {

    public required int Index { get; init; }

    public required string File { get; init; }

    public double3 RotationDeg { get; init; }

    public ModelFit Fit { get; init; }

    public double3 FitSize { get; init; }

    public double3 Offset { get; init; }

    // Times its own size, about its origin.
    public double3 Scale { get; init; } = double3.One;

    public IReadOnlyList<HullPieceData>? Pieces { get; init; }

    public override string ToString() => $"{File} ({Fit})";

}

// Renderer-agnostic registry; the game resolves Index to GPU resources.
public sealed class ModelCatalog {

    private readonly List<ModelDefinition> _models = [];

    public int Count => _models.Count;

    public ModelDefinition this[int index] => _models[index];

    public IReadOnlyList<ModelDefinition> Models => _models;

    // A hull of these pieces, the same one for the same pieces.
    public ModelDefinition Register(IReadOnlyList<HullPieceData> pieces) {

        var name = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(pieces)).AsSpan(0, 8));

        return Register($"hulls/{name.ToLowerInvariant()}", pieces: pieces);

    }

    public ModelDefinition Register(string file, double3 rotationDeg = default, ModelFit fit = ModelFit.None, double3 fitSize = default, double3 offset = default, double3? scale = null, IReadOnlyList<HullPieceData>? pieces = null) {

        var normalized = file.Replace('\\', '/');
        var size = scale ?? double3.One;

        foreach (var existing in _models) {

            if (string.Equals(existing.File, normalized, StringComparison.OrdinalIgnoreCase) && existing.RotationDeg == rotationDeg && existing.Fit == fit && existing.FitSize == fitSize && existing.Offset == offset && existing.Scale == size) {

                return existing;

            }

        }

        var model = new ModelDefinition {

            Index = _models.Count,
            File = normalized,
            RotationDeg = rotationDeg,
            Fit = fit,
            FitSize = fitSize,
            Offset = offset,
            Scale = size,
            Pieces = pieces,

        };

        _models.Add(model);

        return model;

    }

}

// Draws the referenced model at the entity's Transform.
public struct ModelInstance {

    public int Model;
    public int? Shroud;
    public double DetailRange;

    // Lets the light through, as walls do that a light far outside them stands for the lamps within.
    public bool Shadowless;

    // Ice and heat on a stage's skin, or how cloth hangs, packed for the mesh shader; zero for none.
    public int3 Skin;

    // Times its own height the model is drawn out by; zero leaves it be.
    public float Stretch;

    // Times its own width it is drawn at; zero leaves it be.
    public float Width;

    // An axis through its origin, along the world's, that it is squeezed flat along, and the share taken off its thickness.
    public float4 Squeeze;

}
