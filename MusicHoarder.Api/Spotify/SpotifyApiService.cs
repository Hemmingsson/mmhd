using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using MusicHoarder.Api.Auth;
using MusicHoarder.Api.Enrichment;
using MusicHoarder.Api.Options;
using MusicHoarder.Api.Persistence;
using MusicHoarder.Api.RateLimiting;

namespace MusicHoarder.Api.Spotify;

public class SpotifyApiService(
    IServiceScopeFactory scopeFactory,
    ISpotifyOAuthService oauthService,
    HttpClient httpClient,
    IMemoryCache cache,
    IOwnerLookupService ownerLookup,
    IOptions<MusicEnricherOptions> options,
    ILogger<SpotifyApiService> logger,
    SpotifyRequestCoordinator coordinator,
    TimeProvider time,
    IOptions<SpotifyOptions> spotifyOptions) : ISpotifyApiService
{
    private const string BaseUrl = "https://api.spotify.com/v1";
    private static readonly TimeSpan PlaylistsCacheTtl = TimeSpan.FromSeconds(60);
    private const int MaxRetries = 3;
    private const int MaxPlaylistProgressEntries = 32;
    private const int MaxResumablePlaylists = 5_000;
    private readonly object playlistGateLock = new();
    private readonly Dictionary<string, PlaylistReadGate> playlistGates = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PlaylistProgress> playlistProgress = new(StringComparer.Ordinal);

    public async Task<string?> GetAccountRevisionAsync(CancellationToken ct = default)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MusicHoarderDbContext>();
        var ownerId = ownerLookup.OwnerUserId;
        var settings = await db.SpotifySettings.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(s => s.OwnerUserId == ownerId)
            .Select(s => new { s.ConnectedAtUtc, s.AccessToken, s.RefreshToken, s.ClientId, s.ClientSecret })
            .FirstOrDefaultAsync(ct);
        if (settings is not { ConnectedAtUtc: not null, AccessToken.Length: > 0, RefreshToken.Length: > 0 })
            return null;
        var (clientId, clientSecret) = SpotifyAppCredentialsResolver.Resolve(
            settings.ClientId is not null && settings.ClientSecret is not null
                ? new SpotifySettings { ClientId = settings.ClientId, ClientSecret = settings.ClientSecret }
                : null,
            spotifyOptions.Value);
        // This opaque revision is a cache namespace, not a credential. Access/refresh token
        // rotation does not change it; reconnect and app-credential changes do.
        var identity = $"{ownerId:N}|{settings.ConnectedAtUtc.Value:O}|{clientId ?? ""}|{clientSecret ?? ""}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    public async Task<SpotifyLikedSongsResponse> GetLikedSongsAsync(int offset = 0, int limit = 50, CancellationToken ct = default)
    {
        limit = Math.Clamp(limit, 1, 50);
        offset = Math.Max(offset, 0);

        var json = await SendAuthenticatedRequestAsync($"{BaseUrl}/me/tracks?offset={offset}&limit={limit}", ct);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var total = root.GetProperty("total").GetInt32();
        var items = ParseSavedTracks(root.GetProperty("items"));

        return new SpotifyLikedSongsResponse(total, offset, limit, items);
    }

    public async Task<SpotifyPlaylistsResponse> GetPlaylistsAsync(CancellationToken ct = default)
    {
        var accountRevision = await GetAccountRevisionAsync(ct);
        var ownerId = ownerLookup.OwnerUserId;
        var playlistsCacheKey = $"spotify_playlists:{ownerId:N}:{accountRevision ?? "disconnected"}";
        if (cache.TryGetValue(playlistsCacheKey, out SpotifyPlaylistsResponse? cached) && cached is not null)
        {
            await EnsureAccountRevisionAsync(accountRevision, ct);
            return cached;
        }

        var progressKey = $"{ownerId:N}:{accountRevision ?? "disconnected"}";
        var gate = RetainPlaylistGate(progressKey);
        var entered = false;
        try
        {
            await gate.Semaphore.WaitAsync(ct);
            entered = true;
            await EnsureAccountRevisionAsync(accountRevision, ct);
            if (cache.TryGetValue(playlistsCacheKey, out cached) && cached is not null) return cached;

            PlaylistProgress? progress;
            lock (playlistGateLock)
                playlistProgress.TryGetValue(progressKey, out progress);
            var items = progress?.Items.ToList() ?? [];
            var nextUrl = progress?.NextUrl ?? $"{BaseUrl}/me/playlists?limit=50";
            var pages = 0;
            if (progress is not null)
            {
                var first = await FetchPlaylistPageAsync($"{BaseUrl}/me/playlists?limit=50", ct);
                if (first.Total != progress.Total || !first.Items.Select(x => x.SpotifyId).SequenceEqual(progress.FirstPageIds, StringComparer.Ordinal))
                {
                    items.Clear();
                    nextUrl = $"{BaseUrl}/me/playlists?limit=50";
                    progress = null;
                }
            }

            try
            {
                while (nextUrl is not null)
                {
                    var page = await FetchPlaylistPageAsync(nextUrl, ct);
                    items.AddRange(page.Items);
                    pages++;
                    nextUrl = page.NextUrl;
                    if (nextUrl is not null)
                    {
                        var firstIds = progress?.FirstPageIds ?? (pages == 1 ? page.Items.Select(x => x.SpotifyId).ToArray() : []);
                        var total = progress?.Total ?? page.Total;
                        if (items.Count <= MaxResumablePlaylists)
                        {
                            progress = new PlaylistProgress(items.ToArray(), nextUrl, firstIds, total);
                            lock (playlistGateLock)
                            {
                                playlistProgress[progressKey] = progress;
                                while (playlistProgress.Count > MaxPlaylistProgressEntries)
                                {
                                    var oldest = playlistProgress.Keys.First(key => key != progressKey);
                                    playlistProgress.Remove(oldest);
                                }
                            }
                        }
                        else
                        {
                            lock (playlistGateLock) playlistProgress.Remove(progressKey);
                            progress = null;
                        }
                    }
                    if (pages > 200) throw new InvalidOperationException("Spotify playlist pagination exceeded 200 pages.");
                }
            }
            catch (SpotifyRateLimitException)
            {
                await EnsureAccountRevisionAsync(accountRevision, ct);
                throw;
            }

            await EnsureAccountRevisionAsync(accountRevision, ct);
            var response = new SpotifyPlaylistsResponse(items);
            lock (playlistGateLock) playlistProgress.Remove(progressKey);
            cache.Set(playlistsCacheKey, response, PlaylistsCacheTtl);
            return response;
        }
        catch (SpotifyAccountChangedException)
        {
            lock (playlistGateLock) playlistProgress.Remove(progressKey);
            throw;
        }
        finally
        {
            if (entered) gate.Semaphore.Release();
            ReleasePlaylistGate(progressKey, gate);
        }
    }

    private async Task<(List<SpotifyPlaylistItem> Items, string? NextUrl, int Total)> FetchPlaylistPageAsync(string url, CancellationToken ct)
    {
        var json = await SendAuthenticatedRequestAsync(url, ct);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var items = root.GetProperty("items").EnumerateArray().Select(ParsePlaylist).ToList();
        var next = root.GetProperty("next").ValueKind == JsonValueKind.String ? root.GetProperty("next").GetString() : null;
        var total = root.TryGetProperty("total", out var totalElement) && totalElement.TryGetInt32(out var value) ? value : -1;
        return (items, next, total);
    }

    private PlaylistReadGate RetainPlaylistGate(string key)
    {
        lock (playlistGateLock)
        {
            if (!playlistGates.TryGetValue(key, out var gate)) playlistGates[key] = gate = new PlaylistReadGate();
            gate.References++;
            return gate;
        }
    }

    private void ReleasePlaylistGate(string key, PlaylistReadGate gate)
    {
        lock (playlistGateLock)
        {
            if (--gate.References == 0)
            {
                playlistGates.Remove(key);
                gate.Semaphore.Dispose();
            }
        }
    }

    private sealed class PlaylistReadGate { public SemaphoreSlim Semaphore { get; } = new(1, 1); public int References; }
    private sealed record PlaylistProgress(IReadOnlyList<SpotifyPlaylistItem> Items, string NextUrl, IReadOnlyList<string> FirstPageIds, int Total);

    public async Task<SpotifyPlaylistTracksResponse> GetPlaylistTracksAsync(string playlistId, int offset = 0, int limit = 50, CancellationToken ct = default)
    {
        limit = Math.Clamp(limit, 1, 50);
        offset = Math.Max(offset, 0);

        var fields = "total,items(added_at,item(id,name,duration_ms,external_ids(isrc),artists(name),album(name,images)))";
        var url = $"{BaseUrl}/playlists/{Uri.EscapeDataString(playlistId)}/items?offset={offset}&limit={limit}&fields={Uri.EscapeDataString(fields)}";
        var json = await SendAuthenticatedRequestAsync(url, ct);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var total = root.GetProperty("total").GetInt32();
        var items = ParsePlaylistTracks(root.GetProperty("items"));

        return new SpotifyPlaylistTracksResponse(total, offset, limit, items);
    }

    public async Task<SpotifyPlaylistLookupResult> GetPlaylistAsync(string playlistId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(playlistId))
            return new SpotifyPlaylistLookupResult(false, null, false, "No playlist id supplied.");

        // Direct playlist fetch works for any accessible playlist id, unlike scanning /me/playlists.
        var fields = "id,name,description,images,owner(display_name),snapshot_id,items(total)";
        var url = $"{BaseUrl}/playlists/{Uri.EscapeDataString(playlistId)}?fields={Uri.EscapeDataString(fields)}";

        try
        {
            var json = await SendAuthenticatedRequestAsync(url, ct);
            using var doc = JsonDocument.Parse(json);
            return new SpotifyPlaylistLookupResult(true, ParsePlaylist(doc.RootElement), false, null);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            // 404: Spotify blocks editorial/algorithmic playlists for personal API apps (since Nov 2024),
            // or the playlist simply doesn't exist. Either way it's unreachable via the Web API.
            return new SpotifyPlaylistLookupResult(false, null, true,
                "Spotify blocks editorial and algorithmic playlists for personal API apps, or the playlist does not exist.");
        }
    }

    private async Task<string> SendAuthenticatedRequestAsync(string url, CancellationToken ct)
    {
        var startingRevision = await GetAccountRevisionAsync(ct);
        if (startingRevision is null)
            throw new SpotifyNotConnectedException();
        var accessToken = await GetAccessTokenAsync(ct);
        await EnsureAccountRevisionAsync(startingRevision, ct);

        for (var attempt = 0; attempt <= MaxRetries; attempt++)
        {
            var endpoint = EndpointFamily(url);
            using var permit = await AcquireAccountPermitAsync(endpoint, ct);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

            using var response = await httpClient.SendAsync(request, ct);
            await EnsureAccountRevisionAsync(startingRevision, ct);
            if (response.StatusCode != HttpStatusCode.TooManyRequests)
                coordinator.RecordResponse(response, endpoint, "owner_oauth");

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                // A wait past the cap (an exhausted quota asks for hours) is not slept out: the 429
                // surfaces as an HttpRequestException below instead of hanging the sync.
                var retryAfter = await coordinator.RegisterRateLimitAsync(response, endpoint, "owner_oauth", ct);
                coordinator.RecordResponse(response, endpoint, "owner_oauth", "rate_limited", retryAfter);
                if (retryAfter <= TimeSpan.FromSeconds(options.Value.SpotifyApiMaxInlineRetryAfterSeconds)
                    && attempt < MaxRetries)
                {
                    logger.LogWarning("Spotify rate limited. Retrying after {Delay}s (attempt {Attempt}/{Max})",
                        retryAfter.TotalSeconds, attempt + 1, MaxRetries);
                    permit.Dispose();
                    await Task.Delay(coordinator.AddRetryJitter(retryAfter), time, ct);
                    continue;
                }
                throw new SpotifyRateLimitException(retryAfter, response.StatusCode);
            }

            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                permit.Dispose();
                if (attempt == 0)
                {
                    logger.LogInformation("Spotify returned 401, attempting token refresh");
                    var refreshResult = await oauthService.RefreshAccessTokenAsync(ct);
                    if (refreshResult.Success)
                    {
                        accessToken = await GetAccessTokenAsync(ct);
                        continue;
                    }
                }

                throw new SpotifyNotConnectedException();
            }

            // Transient upstream errors (502/503/504 — Spotify gateway hiccups, and 500s) abort a
            // paged operation on a single blip otherwise. Retry with exponential backoff so a long
            // liked-songs/playlist snapshot survives one bad response instead of failing the whole run.
            if ((int)response.StatusCode >= 500 && attempt < MaxRetries)
            {
                var backoff = TimeSpan.FromSeconds(Math.Pow(2, attempt)); // 1s, 2s, 4s
                logger.LogWarning("Spotify returned {Status}. Retrying after {Delay}s (attempt {Attempt}/{Max})",
                    (int)response.StatusCode, backoff.TotalSeconds, attempt + 1, MaxRetries);
                permit.Dispose();
                await Task.Delay(backoff, time, ct);
                continue;
            }

            if (!response.IsSuccessStatusCode)
                response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadAsStringAsync(ct);
            await EnsureAccountRevisionAsync(startingRevision, ct);
            return body;
        }

        throw new SpotifyRateLimitException(TimeSpan.Zero);
    }

    private async Task EnsureAccountRevisionAsync(string? expected, CancellationToken ct)
    {
        if (!string.Equals(await GetAccountRevisionAsync(ct), expected, StringComparison.Ordinal))
            throw new SpotifyAccountChangedException();
    }

    private async Task<SpotifyAttemptLease> AcquireAccountPermitAsync(string endpoint, CancellationToken ct)
    {
        try
        {
            return await coordinator.AcquireAsync("owner_oauth", endpoint, ct);
        }
        catch (ProviderRateLimitedException ex)
        {
            // Deferral before a wire request has the same account contract as a Spotify 429.
            throw new SpotifyRateLimitException(ex.RetryAfter);
        }
    }

    private static string EndpointFamily(string url)
    {
        var segments = new Uri(url).AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length > 1 ? segments[1] : "unknown";
    }

    private async Task<string> GetAccessTokenAsync(CancellationToken ct)
    {
        await oauthService.EnsureValidTokenAsync(ct);

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MusicHoarderDbContext>();
        var ownerId = ownerLookup.OwnerUserId;
        var settings = await db.SpotifySettings
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.OwnerUserId == ownerId, ct);

        if (settings is null || !settings.IsConnected || string.IsNullOrWhiteSpace(settings.AccessToken))
            throw new SpotifyNotConnectedException();

        return settings.AccessToken;
    }

    private static List<SpotifyTrackItem> ParseSavedTracks(JsonElement items)
    {
        var result = new List<SpotifyTrackItem>();
        foreach (var item in items.EnumerateArray())
        {
            var addedAt = item.GetProperty("added_at").GetDateTime();
            var track = item.GetProperty("track");
            var parsed = ParseTrackObject(track, addedAt);
            if (parsed is not null)
                result.Add(parsed);
        }
        return result;
    }

    private static List<SpotifyTrackItem> ParsePlaylistTracks(JsonElement items)
    {
        var result = new List<SpotifyTrackItem>();
        foreach (var item in items.EnumerateArray())
        {
            var addedAt = item.TryGetProperty("added_at", out var addedAtProp) && addedAtProp.ValueKind == JsonValueKind.String
                ? addedAtProp.GetDateTime()
                : DateTime.MinValue;

            if (!item.TryGetProperty("item", out var track) || track.ValueKind != JsonValueKind.Object)
                continue;

            var parsed = ParseTrackObject(track, addedAt);
            if (parsed is not null)
                result.Add(parsed);
        }
        return result;
    }

    private static SpotifyTrackItem? ParseTrackObject(JsonElement track, DateTime addedAt)
    {
        if (track.ValueKind == JsonValueKind.Null)
            return null;

        var id = track.TryGetProperty("id", out var idProp) && idProp.ValueKind == JsonValueKind.String
            ? idProp.GetString() ?? ""
            : "";

        if (string.IsNullOrEmpty(id))
            return null;

        var name = track.TryGetProperty("name", out var nameProp) && nameProp.ValueKind == JsonValueKind.String
            ? nameProp.GetString() ?? ""
            : "";

        var durationMs = track.TryGetProperty("duration_ms", out var durProp)
            ? durProp.GetInt32()
            : 0;

        var artist = "";
        if (track.TryGetProperty("artists", out var artists) && artists.ValueKind == JsonValueKind.Array)
        {
            var artistNames = new List<string>();
            foreach (var a in artists.EnumerateArray())
            {
                if (a.TryGetProperty("name", out var an) && an.ValueKind == JsonValueKind.String)
                    artistNames.Add(an.GetString()!);
            }
            artist = string.Join(", ", artistNames);
        }

        var album = "";
        string? albumArt = null;
        if (track.TryGetProperty("album", out var albumObj) && albumObj.ValueKind == JsonValueKind.Object)
        {
            if (albumObj.TryGetProperty("name", out var albumName) && albumName.ValueKind == JsonValueKind.String)
                album = albumName.GetString() ?? "";

            if (albumObj.TryGetProperty("images", out var images) && images.ValueKind == JsonValueKind.Array && images.GetArrayLength() > 0)
            {
                var firstImage = images[0];
                if (firstImage.TryGetProperty("url", out var imgUrl) && imgUrl.ValueKind == JsonValueKind.String)
                    albumArt = imgUrl.GetString();
            }
        }

        string? isrc = null;
        if (track.TryGetProperty("external_ids", out var externalIds) && externalIds.ValueKind == JsonValueKind.Object
            && externalIds.TryGetProperty("isrc", out var isrcProp) && isrcProp.ValueKind == JsonValueKind.String)
            isrc = isrcProp.GetString();

        return new SpotifyTrackItem(id, name, artist, album, albumArt, durationMs, addedAt, isrc);
    }

    private static SpotifyPlaylistItem ParsePlaylist(JsonElement item)
    {
        var id = item.GetProperty("id").GetString() ?? "";
        var name = item.TryGetProperty("name", out var nameProp) && nameProp.ValueKind == JsonValueKind.String
            ? nameProp.GetString() ?? ""
            : "";

        string? description = null;
        if (item.TryGetProperty("description", out var descProp) && descProp.ValueKind == JsonValueKind.String)
            description = descProp.GetString();

        string? imageUrl = null;
        if (item.TryGetProperty("images", out var images) && images.ValueKind == JsonValueKind.Array && images.GetArrayLength() > 0)
        {
            if (images[0].TryGetProperty("url", out var imgUrl) && imgUrl.ValueKind == JsonValueKind.String)
                imageUrl = imgUrl.GetString();
        }

        var trackCount = 0;
        if (item.TryGetProperty("items", out var items)
            && items.ValueKind == JsonValueKind.Object
            && items.TryGetProperty("total", out var totalProp))
            trackCount = totalProp.GetInt32();

        string? ownerName = null;
        if (item.TryGetProperty("owner", out var owner) && owner.TryGetProperty("display_name", out var ownerNameProp))
            ownerName = ownerNameProp.GetString();

        var snapshotId = item.TryGetProperty("snapshot_id", out var snapshotProp) && snapshotProp.ValueKind == JsonValueKind.String
            ? snapshotProp.GetString()
            : null;
        return new SpotifyPlaylistItem(id, name, description, imageUrl, trackCount, ownerName, snapshotId);
    }
}

public class SpotifyNotConnectedException() : Exception("Spotify is not connected.");

public class SpotifyRateLimitException(TimeSpan retryAfter, HttpStatusCode statusCode = HttpStatusCode.TooManyRequests)
    : HttpRequestException($"Spotify rate limited. Retry after {retryAfter.TotalSeconds:F0}s.", null, statusCode)
{
    public TimeSpan RetryAfter { get; } = retryAfter;
}
