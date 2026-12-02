using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using MusicHoarder.Api.Enrichment;

namespace MusicHoarder.Api.Catalog.Selection;

internal sealed record MusicBrainzObservation<T>(T Value, ProfileEvidence Evidence) where T : class
{
    internal static async Task<MusicBrainzObservation<T>?> ReadAsync(string key, Func<Task<T?>> fetch,
        IMemoryCache cache, CancellationToken request)
    {
        var successKey = key + ":success";
        return await cache.GetOrCreateAsync<MusicBrainzObservation<T>?>(key, async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(12);
            try
            {
                var profile = await fetch();
                if (profile == null)
                {
                    cache.Remove(successKey);
                    return null;
                }
                var observation = new MusicBrainzObservation<T>(profile, new("musicbrainz",
                    ProfileSelection.Version(JsonSerializer.Serialize(profile)), "only-source", DateTime.UtcNow, false));
                cache.Set(successKey, observation, TimeSpan.FromDays(7));
                return observation;
            }
            catch (Exception ex) when (!request.IsCancellationRequested &&
                ex is HttpRequestException or ProviderRateLimitedException or OperationCanceledException or JsonException)
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5);
                var last = cache.Get<MusicBrainzObservation<T>>(successKey);
                return last == null ? null : last with { Evidence = last.Evidence with { Stale = true } };
            }
        });
    }
}
