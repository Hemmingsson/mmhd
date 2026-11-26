using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MusicHoarder.Api.Spotify;

/// <summary>Process-wide bounded cache and single-flight coordinator for successful catalog JSON.</summary>
public sealed class SpotifyCatalogResponseCache(TimeProvider time)
{
    internal const int MaxEntries = 512;
    internal const int MaxBytes = 4 * 1024 * 1024;
    internal const int MaxEntryBytes = 512 * 1024;
    internal const int MaxInflight = 128;
    internal static readonly TimeSpan Ttl = TimeSpan.FromMinutes(5);

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _lru = new();
    private readonly Dictionary<string, TaskCompletionSource<string?>> _inflight = new(StringComparer.Ordinal);
    private long _bytes;
    private TaskCompletionSource _capacityChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Build an opaque key; neither URL nor credential material is retained as a cache key.</summary>
    public static string CreateKey(string clientId, string clientSecret, string url)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Append(hash, clientId);
        Append(hash, clientSecret);
        Append(hash, url);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public async Task<string?> GetOrCreateAsync(
        string key,
        Func<CancellationToken, Task<string?>> factory,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TaskCompletionSource<string?>? completion = null;
            Task<string?>? shared = null;
            Task? capacity = null;
            var start = false;
            lock (_gate)
            {
                if (TryRead(key, out var value)) return value;
                if (_inflight.TryGetValue(key, out completion))
                    shared = completion.Task;
                else if (_inflight.Count < MaxInflight)
                {
                    completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    _ = completion.Task.ContinueWith(
                        static task => _ = task.Exception,
                        CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                    _inflight.Add(key, completion);
                    shared = completion.Task;
                    start = true;
                }
                else
                    capacity = _capacityChanged.Task;
            }

            if (capacity is not null)
            {
                // A freed slot is only a wake-up: another caller may have cached or started this key.
                await capacity.WaitAsync(cancellationToken).ConfigureAwait(false);
                continue;
            }
            if (start) _ = PopulateAsync(key, completion!, factory);
            return await shared!.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task PopulateAsync(string key, TaskCompletionSource<string?> completion, Func<CancellationToken, Task<string?>> factory)
    {
        try
        {
            var value = await factory(CancellationToken.None).ConfigureAwait(false);
            if (IsSuccessfulJson(value) && Encoding.UTF8.GetByteCount(value!) <= MaxEntryBytes)
                Store(key, value!);
            completion.TrySetResult(value);
        }
        catch (OperationCanceledException ex) { completion.TrySetCanceled(ex.CancellationToken); }
        catch (Exception ex) { completion.TrySetException(ex); }
        finally
        {
            lock (_gate)
            {
                if (_inflight.TryGetValue(key, out var current) && ReferenceEquals(current, completion))
                {
                    _inflight.Remove(key);
                    var changed = _capacityChanged;
                    _capacityChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    changed.TrySetResult();
                }
            }
        }
    }

    private bool TryRead(string key, out string value)
    {
        value = "";
        if (!_entries.TryGetValue(key, out var entry)) return false;
        if (entry.ExpiresAt <= time.GetUtcNow())
        {
            Remove(key, entry);
            return false;
        }
        _lru.Remove(entry.Node);
        entry.Node = _lru.AddLast(key);
        value = entry.Value;
        return true;
    }

    private void Store(string key, string value)
    {
        // Budget retained UTF-16 characters; wire admission remains separately limited above.
        var size = 2L * value.Length;
        lock (_gate)
        {
            if (_entries.Remove(key, out var old))
            {
                _lru.Remove(old.Node);
                _bytes -= old.Bytes;
            }
            while (_entries.Count >= MaxEntries || _bytes + size > MaxBytes)
            {
                var first = _lru.First;
                if (first is null) break;
                var evictedKey = first.Value;
                _lru.RemoveFirst();
                if (_entries.Remove(evictedKey, out var evicted)) _bytes -= evicted.Bytes;
            }
            var node = _lru.AddLast(key);
            _entries[key] = new(value, size, time.GetUtcNow() + Ttl, node);
            _bytes += size;
        }
    }

    private void Remove(string key, Entry entry)
    {
        _entries.Remove(key);
        _lru.Remove(entry.Node);
        _bytes -= entry.Bytes;
    }

    private static bool IsSuccessfulJson(string? value)
    {
        if (value is null) return false;
        try { using var document = JsonDocument.Parse(value); return document.RootElement.ValueKind == JsonValueKind.Object; }
        catch (JsonException) { return false; }
    }

    private static void Append(IncrementalHash hash, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        Span<byte> length = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(length, bytes.Length);
        hash.AppendData(length);
        hash.AppendData(bytes);
    }

    private sealed class Entry(string value, long bytes, DateTimeOffset expiresAt, LinkedListNode<string> node)
    {
        public string Value { get; } = value;
        public long Bytes { get; } = bytes;
        public DateTimeOffset ExpiresAt { get; } = expiresAt;
        public LinkedListNode<string> Node { get; set; } = node;
    }
}
