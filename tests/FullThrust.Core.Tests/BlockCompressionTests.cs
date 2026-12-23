using System.Buffers.Binary;
using FullThrust.Core.Rendering;

namespace FullThrust.Core.Tests;

public class BlockCompressionTests {

    private const int Size = 8;

    private static readonly int[] Weights = [0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64];

    [Fact]
    public void Bc7KeepsAGradientAndItsAlpha() {

        var source = Gradient();
        var output = new byte[BlockCompression.Bytes(Size, Size, BlockCompression.Bc7BlockBytes)];

        BlockCompression.EncodeBc7(source, Size, Size, output, 0);

        for (var i = 0; i < Size * Size; i++) {

            var (block, pixel) = Locate(i);
            var bits = BinaryPrimitives.ReadUInt128LittleEndian(output.AsSpan(block * 16, 16));

            Assert.Equal(1u << 6, (uint)(bits & 0x7F));

            // The first index is a bit short, its top bit being zero by definition.
            var weight = Weights[pixel == 0 ? Bits(bits, 65, 3) : Bits(bits, 64 + pixel * 4, 4)];

            for (var c = 0; c < 4; c++) {

                var low = Bits(bits, 7 + c * 14, 7) << 1 | Bits(bits, 63, 1);
                var high = Bits(bits, 14 + c * 14, 7) << 1 | Bits(bits, 64, 1);

                Assert.InRange(((64 - weight) * low + weight * high + 32) >> 6, source[i * 4 + c] - 6, source[i * 4 + c] + 6);

            }

        }

    }

    [Fact]
    public void Bc5KeepsRedAndGreenApart() {

        var source = Gradient();
        var output = new byte[BlockCompression.Bytes(Size, Size, BlockCompression.Bc5BlockBytes)];

        BlockCompression.EncodeBc5(source, Size, Size, output, 0);

        for (var i = 0; i < Size * Size; i++) {

            var (block, pixel) = Locate(i);

            for (var c = 0; c < 2; c++) {

                Assert.InRange(Channel(output.AsSpan(block * 16 + c * 8, 8), pixel), source[i * 4 + c] - 6, source[i * 4 + c] + 6);

            }

        }

    }

    private static byte[] Gradient() {

        var pixels = new byte[Size * Size * 4];

        for (var i = 0; i < Size * Size; i++) {

            var along = i % Size + i / Size;

            pixels[i * 4] = (byte)(40 + along * 10);
            pixels[i * 4 + 1] = (byte)(200 - along * 8);
            pixels[i * 4 + 2] = (byte)(90 + along * 4);
            pixels[i * 4 + 3] = (byte)(255 - along * 6);

        }

        return pixels;

    }

    private static (int Block, int Pixel) Locate(int i) {

        var (x, y) = (i % Size, i / Size);

        return (y / 4 * (Size / 4) + x / 4, y % 4 * 4 + x % 4);

    }

    private static int Bits(UInt128 value, int first, int count) => (int)((value >> first) & ((UInt128.One << count) - 1));

    private static int Channel(ReadOnlySpan<byte> block, int pixel) {

        var (a, b) = ((int)block[0], (int)block[1]);
        var index = (int)(BinaryPrimitives.ReadUInt64LittleEndian(block) >> (16 + pixel * 3)) & 7;

        return index switch {

            0 => a,
            1 => b,
            _ when a > b => ((8 - index) * a + (index - 1) * b) / 7,
            6 => 0,
            7 => 255,
            _ => ((6 - index) * a + (index - 1) * b) / 5,

        };

    }

}
