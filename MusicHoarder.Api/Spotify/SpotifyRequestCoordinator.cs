using System.Diagnostics.Metrics;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;
using MusicHoarder.Api.Enrichment;
using MusicHoarder.Api.Options;
using MusicHoarder.Api.RateLimiting;

namespace MusicHoarder.Api.Spotify;

/// <summary>
/// Single-process coordination for Spotify Web API wire attempts (both OAuth paths). Spotify's
/// July 2026 docs describe Development Mode quota as developer-account scoped across Client IDs;
/// cooldowns are therefore shared conservatively across this process. This is not distributed
/// across API replicas and is deliberately not durable across restarts.
/// </summary>
public sealed class SpotifyRequestCoordinator(IOptions<MusicEnricherOptions> options, TimeProvider time)
{
    private static readonly Meter Meter = new("MusicHoarder.Spotify");
    private static readonly Counter<long> Attempts = Meter.CreateCounter<long>("spotify.webapi.attempts");
    private static readonly Counter<long> Responses = Meter.CreateCounter<long>("spotify.webapi.responses");
    private static readonly UpDownCounter<long> Waiting = Meter.CreateUpDownCounter<long>("spotify.webapi.waiting");
    private static readonly UpDownCounter<long> InFlight = Meter.CreateUpDownCounter<long>("spotify.webapi.in_flight");
    private static readonly Counter<long> RateLimited = Meter.CreateCounter<long>("spotify.webapi.rate_limited");
    private static readonly Histogram<double> RetryAfter = Meter.CreateHistogram<double>("spotify.webapi.retry_after", "s");
    private readonly SemaphoreSlim _queue = new(1, 1);
    private readonly object _gate = new();
    private DateTimeOffset _nextPermit;
    private DateTimeOffset _cooldownUntil;
    private string? _cooldownReason;
    private int _waitingCount;
    private int _inFlightCount;

    public SpotifyCoordinatorHealth Snapshot
    {
        get
        {
            lock (_gate)
            {
                var active = _cooldownUntil > time.GetUtcNow();
                return new(null, active, active ? _cooldownUntil : null, active ? _cooldownReason : null, _waitingCount, _inFlightCount);
            }
        }
    }

    public async Task<SpotifyAttemptLease> AcquireAsync(string authPath, string endpoint, CancellationToken ct)
    {
        lock (_gate) _waitingCount++;
        Waiting.Add(1, new KeyValuePair<string, object?>("auth_path", authPath));
        try
        {
            while (true)
            {
                await _queue.WaitAsync(ct);
                var wait = TimeSpan.Zero;
                var acquired = false;
                try
                {
                    var now = time.GetUtcNow();
                    lock (_gate)
                    {
                        if (_cooldownUntil > now)
                        {
                            wait = _cooldownUntil - now;
                            if (wait > TimeSpan.FromSeconds(options.Value.SpotifyApiMaxInlineRetryAfterSeconds))
                                throw new ProviderRateLimitedException(wait);
                        }
                        else if (_nextPermit > now)
                            wait = _nextPermit - now;
                        else
                        {
                            var spacing = TimeSpan.FromSeconds(1d / Math.Clamp(options.Value.SpotifyApiRequestsPerSecond, 1, 20));
                            _nextPermit = now + spacing;
                            acquired = true;
                        }
                    }
                }
                finally { _queue.Release(); }

                if (!acquired)
                {
                    await Task.Delay(wait, time, ct);
                    continue;
                }

                    Attempts.Add(1, new KeyValuePair<string, object?>("auth_path", authPath), new KeyValuePair<string, object?>("endpoint", endpoint));
                    InFlight.Add(1, new KeyValuePair<string, object?>("auth_path", authPath));
                    lock (_gate) _inFlightCount++;
                    return new SpotifyAttemptLease(() =>
                    {
                        lock (_gate) _inFlightCount--;
                        InFlight.Add(-1, new KeyValuePair<string, object?>("auth_path", authPath));
                    });
            }
        }
        finally
        {
            lock (_gate) { if (_waitingCount > 0) _waitingCount--; }
            Waiting.Add(-1, new KeyValuePair<string, object?>("auth_path", authPath));
        }
    }

    public async Task<TimeSpan> RegisterRateLimitAsync(HttpResponseMessage response, string endpoint, string authPath, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var retry = ReadRetryDelay(response, now);
        var until = now + retry;
        var reason = await ReadReasonAsync(response, ct);
        lock (_gate)
        {
            if (until > _cooldownUntil) { _cooldownUntil = until; _cooldownReason = reason ?? "rate_limit"; }
        }
        RateLimited.Add(1,
            new KeyValuePair<string, object?>("auth_path", authPath),
            new KeyValuePair<string, object?>("endpoint", endpoint),
            new KeyValuePair<string, object?>("reason", reason ?? "rate_limit"));
        return retry;
    }

    /// <summary>Positive-only jitter: never retries before Spotify's complete Retry-After.</summary>
    public TimeSpan AddRetryJitter(TimeSpan retryAfter)
    {
        var jitter = TimeSpan.FromMilliseconds(Random.Shared.Next(0, 251));
        return retryAfter > TimeSpan.MaxValue - jitter ? TimeSpan.MaxValue : retryAfter + jitter;
    }

    private static TimeSpan ReadRetryDelay(HttpResponseMessage response, DateTimeOffset now)
    {
        TimeSpan? parsed;
        try
        {
            parsed = RetryAfterHeader.Read(response, now);
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentOutOfRangeException)
        {
            parsed = null;
        }

        var retry = parsed is { } delay && delay > TimeSpan.Zero ? delay : TimeSpan.FromSeconds(5);
        // Preserve long waits without overflowing DateTimeOffset. An unrepresentable deadline
        // stays blocked until the latest representable instant, rather than retrying immediately.
        var remaining = DateTimeOffset.MaxValue - now;
        return retry > remaining ? remaining : retry;
    }

    public void RecordResponse(HttpResponseMessage response, string endpoint, string authPath, string? reason = null, TimeSpan? retryAfter = null)
    {
        Responses.Add(1,
            new KeyValuePair<string, object?>("auth_path", authPath),
            new KeyValuePair<string, object?>("endpoint", endpoint),
            new KeyValuePair<string, object?>("status", (int)response.StatusCode),
            new KeyValuePair<string, object?>("reason", reason ?? "none"));
        if (retryAfter is { } delay)
            RetryAfter.Record(delay.TotalSeconds,
                new KeyValuePair<string, object?>("auth_path", authPath),
                new KeyValuePair<string, object?>("endpoint", endpoint));
    }

    private static async Task<string?> ReadReasonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            if (response.Content.Headers.ContentLength is > 16_384) return null;
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            var buffer = new byte[16_385];
            var count = 0;
            while (count < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(count, buffer.Length - count), ct);
                if (read == 0) break;
                count += read;
            }
            if (count > 16_384) return null;
            using var doc = JsonDocument.Parse(buffer.AsMemory(0, count));
            var parsed = doc.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("reason", out var reason)
                && reason.ValueKind == JsonValueKind.String
                && reason.GetString() is { } value
                ? value : null;
            return parsed is "QUOTA_EXCEEDED" or "RATE_LIMITED" ? parsed : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or IOException) { return null; }
    }
}

public sealed record SpotifyCoordinatorHealth(bool? Connected, bool IsCoolingDown, DateTimeOffset? CooldownUntil, string? Reason, int Waiting, int InFlight);
public sealed class SpotifyAttemptLease(Action dispose) : IDisposable
{
    private Action? _dispose = dispose;
    public void Dispose() => Interlocked.Exchange(ref _dispose, null)?.Invoke();
}
