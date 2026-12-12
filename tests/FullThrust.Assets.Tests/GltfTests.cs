using Brutal.Numerics;
using Brutal.TextureApi;
using FullThrust.Core.Rendering;

namespace FullThrust.Assets.Tests;

public class GltfTests {

    [Fact]
    public void GeneratedModelsSurviveAGlbRoundTrip() {

        var mesh = new MeshBuilder();
        var checker = new byte[4 * 4 * 4];

        for (var i = 0; i < 16; i++) {

            checker[i * 4] = (byte)((i + i / 4) % 2 * 255);
            checker[i * 4 + 3] = 255;

        }

        var material = new MaterialData { Name = "painted", BaseColor = new float4(0.5f, 0.6f, 0.7f, 1), Metallic = 0.25f, Roughness = 0.75f, Emissive = new float3(0.1f, 0, 0) };
        material.AlphaMode = AlphaMode.Mask;
        material.AlphaCutoff = 0.37f;
        material.Emissive = new float3(24, 12, 6);

        material.BaseColorTexture = mesh.AddTexture(new TextureData { Name = "checker", Width = 4, Height = 4, Pixels = checker, Srgb = true });

        var paint = mesh.AddMaterial(material);
        var metal = mesh.AddMaterial(new MaterialData { Name = "metal", Metallic = 1, Roughness = 0.3f });

        mesh.Cylinder(1, -2, 2, paint, 32);
        mesh.Box(new float3(-0.1f, -1, -1.2f), new float3(0.1f, 1, -0.9f), metal);

        var model = mesh.Build("roundtrip");
        var path = Path.Combine(Path.GetTempPath(), $"fullthrust-{Guid.NewGuid():N}.glb");

        try {

            GltfModelWriter.WriteGlb(model, path);

            var loaded = GltfModelLoader.Load(path);

            Assert.Equal(model.TriangleCount, loaded.TriangleCount);
            Assert.Equal(model.BoundsMin, loaded.BoundsMin);
            Assert.Equal(model.BoundsMax, loaded.BoundsMax);
            Assert.Equal(2, loaded.Materials.Length);

            var painted = loaded.Materials[0];

            Assert.Equal(material.BaseColor, painted.BaseColor);
            Assert.Equal(0.25f, painted.Metallic);
            Assert.Equal(0.75f, painted.Roughness);
            Assert.Equal(material.Emissive, painted.Emissive);
            Assert.Equal(material.AlphaMode, painted.AlphaMode);
            Assert.Equal(material.AlphaCutoff, painted.AlphaCutoff);

            var texture = loaded.Textures[painted.BaseColorTexture];

            Assert.True(texture.Srgb);
            Assert.Equal(checker, texture.Pixels);

        } finally {

            File.Delete(path);

        }

    }

    [Fact]
    public void PngEncoderOutputDecodes() {

        var pixels = new byte[7 * 5 * 4];

        for (var i = 0; i < pixels.Length; i++) {

            pixels[i] = (byte)(i * 37 % 256);

        }

        var texture = TextureLoader.LoadFromMemory(PngEncoder.Encode(pixels, 7, 5), TextureLoader.FormatType.Png);

        try {

            Assert.Equal(7, texture.Extent.X);
            Assert.Equal(5, texture.Extent.Y);

            var data = texture.ImageData(0, 0, 0);
            var pitch = (int)texture.RowPitch(0).Bytes;

            for (var y = 0; y < 5; y++) {

                Assert.True(data.Slice(y * pitch, 28).SequenceEqual(pixels.AsSpan(y * 28, 28)));

            }

        } finally {

            TextureLoader.Unload(texture);

        }

    }

}
