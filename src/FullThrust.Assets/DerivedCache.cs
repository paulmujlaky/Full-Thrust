using System.Security.Cryptography;
using System.Text;

namespace FullThrust.Assets;

// Results worked out from source files, kept on disk so only the first launch after a change pays for them.
public static class DerivedCache {

    private static readonly TimeSpan Touch = TimeSpan.FromDays(1);
    private static readonly TimeSpan Unused = TimeSpan.FromDays(30);

    public static string Root { get; set; } = Path.Combine("cache", "derived");

    public static string Key(params ReadOnlySpan<string> parts) => Key(Encoding.UTF8.GetBytes(string.Join('\n', parts!)));

    public static string Key(ReadOnlySpan<byte> data) => Convert.ToHexString(SHA256.HashData(data).AsSpan(0, 12));

    // Identifies a source file's contents without reading it.
    public static string Stamp(string path) {

        var info = new FileInfo(path);

        return $"{info.Name}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";

    }

    public static bool Contains(string name, string key) => File.Exists(PathOf(name, key));

    public static byte[]? Read(string name, string key) {

        var path = PathOf(name, key);

        try {

            if (!File.Exists(path)) {

                return null;

            }

            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > Touch) {

                File.SetLastWriteTimeUtc(path, DateTime.UtcNow);

            }

            return File.ReadAllBytes(path);

        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {

            return null;

        }

    }

    // The game runs without its cache, only slower to start, so failing to write one is no error.
    public static void Write(string name, string key, ReadOnlySpan<byte> data) {

        var path = PathOf(name, key);
        var partial = $"{path}.{Guid.NewGuid():N}.tmp";

        try {

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(partial, data);
            File.Move(partial, path, true);

        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {

            try {

                File.Delete(partial);

            } catch (Exception inner) when (inner is IOException or UnauthorizedAccessException) { }

        }

    }

    // Drops entries nothing has read for a month: those of sources since changed or removed.
    public static void Sweep() {

        if (!Directory.Exists(Root)) {

            return;

        }

        foreach (var path in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)) {

            try {

                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > Unused) {

                    File.Delete(path);

                }

            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }

        }

    }

    private static string PathOf(string name, string key) => Path.Combine(Root, $"{name}@{key}.bin");

}
