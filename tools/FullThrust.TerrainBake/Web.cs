using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;

namespace FullThrust.TerrainBake;

// Downloads, whole or in part, tried again when they break off.
public static class Web {

    private static readonly HttpClient Client = new(new SocketsHttpHandler { MaxConnectionsPerServer = 64, PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromMinutes(5) };

    public static long Received;

    // The file's first bytes, or all of it; null where the server has no such file.
    public static byte[]? Get(string address, long first = 0, long count = -1) {

        for (var attempt = 0; ; attempt++) {

            try {

                using var request = new HttpRequestMessage(HttpMethod.Get, address);

                if (count > 0) {

                    request.Headers.Range = new RangeHeaderValue(first, first + count - 1);

                }

                using var response = Client.Send(request, HttpCompletionOption.ResponseHeadersRead);

                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden) {

                    return null;

                }

                response.EnsureSuccessStatusCode();

                using var stream = response.Content.ReadAsStream();
                using var memory = new MemoryStream((int)Math.Max(response.Content.Headers.ContentLength ?? 0, 1024));

                stream.CopyTo(memory);
                Interlocked.Add(ref Received, memory.Length);

                return memory.ToArray();

            } catch (Exception e) when (attempt < 6 && e is HttpRequestException or IOException or TaskCanceledException) {

                Thread.Sleep(500 << attempt);

            }

        }

    }

    // The start of a cloud-optimised TIFF as far as it holds the image no taller than height.
    public static byte[]? Overview(string address, int height, int guess) {

        var bytes = Get(address, 0, guess);

        if (bytes is null) {

            return null;

        }

        using var cog = Cog.Open(bytes, address);
        var end = Pick(cog, height).End;

        if (end <= bytes.Length) {

            return bytes.AsSpan(0, (int)end).ToArray();

        }

        var rest = Get(address, bytes.Length, end - bytes.Length) ?? throw new IOException($"{address} broke off.");

        return [.. bytes, .. rest];

    }

    public static Cog.Image Pick(Cog cog, int height) => cog.Images.FirstOrDefault(i => i.Height <= height) ?? cog.Images[^1];

}

// Keeps the values used last; the same key asked for twice at once is made once.
public sealed class Cache<TKey, TValue>(int capacity, Func<TKey, TValue> make) where TKey : notnull {

    private readonly ConcurrentDictionary<TKey, Entry> _entries = new();

    private long _clock;

    private sealed class Entry(Func<TValue> make) {

        public readonly Lazy<TValue> Value = new(make);
        public long Used;

    }

    public TValue Get(TKey key) {

        if (!_entries.TryGetValue(key, out var entry)) {

            entry = _entries.GetOrAdd(key, k => new Entry(() => make(k)));

            if (_entries.Count > capacity) {

                Trim();

            }

        }

        entry.Used = Interlocked.Increment(ref _clock);

        return entry.Value.Value;

    }

    private void Trim() {

        lock (_entries) {

            if (_entries.Count <= capacity) {

                return;

            }

            foreach (var (key, _) in _entries.ToArray().OrderBy(e => e.Value.Used).Take(capacity / 4)) {

                _entries.TryRemove(key, out _);

            }

        }

    }

}
