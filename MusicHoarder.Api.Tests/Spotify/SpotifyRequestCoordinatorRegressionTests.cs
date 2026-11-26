using System.Net;
using Microsoft.Extensions.Options;
using MusicHoarder.Api.Enrichment;
using MusicHoarder.Api.Options;
using MusicHoarder.Api.Spotify;
using MusicHoarder.Api.Tests.Playback;

namespace MusicHoarder.Api.Tests.Spotify;

/// <summary>Behavioral checks for the coordinator state shared by the account and catalog transports.</summary>
public sealed class SpotifyRequestCoordinatorRegressionTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Account_and_catalog_callers_share_waiting_and_in_flight_accounting()
    {
        var coordinator = CreateCoordinator(new ManualTimeProvider(Start));
        using var accountPermit = await coordinator.AcquireAsync("owner_oauth", "me", CancellationToken.None);
        using var cancellation = new CancellationTokenSource();

        var catalogWaiter = coordinator.AcquireAsync("client_credentials", "search", cancellation.Token);
        await WaitUntilAsync(() => coordinator.Snapshot.Waiting == 1);

        Assert.Equal(1, coordinator.Snapshot.InFlight);
        Assert.Equal(1, coordinator.Snapshot.Waiting);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => catalogWaiter);

        Assert.Equal(0, coordinator.Snapshot.Waiting);
        Assert.Equal(1, coordinator.Snapshot.InFlight);
    }

    [Fact]
    public async Task Disposing_a_permit_once_releases_in_flight_count()
    {
        var coordinator = CreateCoordinator(new ManualTimeProvider(Start));
        var permit = await coordinator.AcquireAsync("owner_oauth", "tracks", CancellationToken.None);

        permit.Dispose();
        permit.Dispose();

        Assert.Equal(0, coordinator.Snapshot.InFlight);
        Assert.Equal(0, coordinator.Snapshot.Waiting);
    }

    [Theory]
    [InlineData("not-json")]
    [InlineData("{\"error\":{\"reason\":\"PRIVATE_DETAIL\"}}")]
    public async Task Rate_limit_reason_is_allowlisted_and_never_exposes_response_text(string body)
    {
        var coordinator = CreateCoordinator(new ManualTimeProvider(Start));
        using var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromHours(2));
        response.Content = new StringContent(body);

        await coordinator.RegisterRateLimitAsync(response, "tracks", "client_credentials", CancellationToken.None);

        Assert.Equal("rate_limit", coordinator.Snapshot.Reason);
        Assert.DoesNotContain("PRIVATE_DETAIL", coordinator.Snapshot.Reason ?? "");
    }

    [Fact]
    public async Task Oversized_rate_limit_body_is_not_parsed_for_reason()
    {
        var coordinator = CreateCoordinator(new ManualTimeProvider(Start));
        using var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromHours(2));
        response.Content = new StringContent("{\"error\":{\"reason\":\"QUOTA_EXCEEDED\"}}" + new string(' ', 20_000));

        await coordinator.RegisterRateLimitAsync(response, "tracks", "client_credentials", CancellationToken.None);

        Assert.Equal("rate_limit", coordinator.Snapshot.Reason);
    }

    [Fact]
    public async Task Long_shared_cooldown_deferral_remains_provider_neutral_at_coordinator_boundary()
    {
        var coordinator = CreateCoordinator(new ManualTimeProvider(Start));
        using var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromHours(2));
        response.Content = new StringContent("{\"error\":{\"reason\":\"QUOTA_EXCEEDED\"}}");
        await coordinator.RegisterRateLimitAsync(response, "tracks", "client_credentials", CancellationToken.None);

        var deferred = await Assert.ThrowsAsync<ProviderRateLimitedException>(
            () => coordinator.AcquireAsync("owner_oauth", "me", CancellationToken.None));

        Assert.Equal(TimeSpan.FromHours(2), deferred.RetryAfter);
        Assert.Equal(0, coordinator.Snapshot.InFlight);
    }

    [Fact]
    public async Task Non_positive_retry_after_is_normalized_to_a_positive_cooldown()
    {
        var time = new ManualTimeProvider(Start);
        var coordinator = CreateCoordinator(time);
        using var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.TryAddWithoutValidation("Retry-After", "-1");

        var retryAfter = await coordinator.RegisterRateLimitAsync(response, "tracks", "owner_oauth", CancellationToken.None);

        Assert.True(retryAfter > TimeSpan.Zero);
        Assert.True(coordinator.Snapshot.CooldownUntil > time.GetUtcNow());
    }

    [Fact]
    public async Task Malformed_retry_after_uses_five_second_fallback()
    {
        var time = new ManualTimeProvider(Start);
        var coordinator = CreateCoordinator(time);
        using var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.TryAddWithoutValidation("Retry-After", "tomorrow-ish");

        var retryAfter = await coordinator.RegisterRateLimitAsync(response, "tracks", "owner_oauth", CancellationToken.None);

        Assert.Equal(TimeSpan.FromSeconds(5), retryAfter);
        Assert.Equal(Start + TimeSpan.FromSeconds(5), coordinator.Snapshot.CooldownUntil);
    }

    [Fact]
    public async Task Http_date_retry_after_preserves_the_requested_remaining_duration()
    {
        var time = new ManualTimeProvider(Start);
        var coordinator = CreateCoordinator(time);
        using var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(Start.AddSeconds(123));

        var retryAfter = await coordinator.RegisterRateLimitAsync(response, "tracks", "owner_oauth", CancellationToken.None);

        Assert.Equal(TimeSpan.FromSeconds(123), retryAfter);
        Assert.Equal(Start.AddSeconds(123), coordinator.Snapshot.CooldownUntil);
    }

    [Fact]
    public async Task Huge_retry_after_does_not_overflow_cooldown_arithmetic()
    {
        var coordinator = CreateCoordinator(new ManualTimeProvider(new DateTimeOffset(9999, 12, 30, 12, 0, 0, TimeSpan.Zero)));
        using var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        // Valid signed 32-bit delta-seconds, representable as a TimeSpan, but beyond
        // DateTimeOffset's range when added to a clock already near the upper boundary.
        response.Headers.TryAddWithoutValidation("Retry-After", "2147483647");

        var result = await Record.ExceptionAsync(() => coordinator.RegisterRateLimitAsync(
            response, "tracks", "owner_oauth", CancellationToken.None));

        Assert.Null(result);
        Assert.True(coordinator.Snapshot.IsCoolingDown);
        Assert.Equal(DateTimeOffset.MaxValue, coordinator.Snapshot.CooldownUntil);
    }

    private static SpotifyRequestCoordinator CreateCoordinator(TimeProvider time)
    {
        var options = Microsoft.Extensions.Options.Options.Create(new MusicEnricherOptions
        {
            SourceDirectory = "/source",
            DestinationDirectory = "/destination",
            SpotifyApiRequestsPerSecond = 20,
            SpotifyApiMaxInlineRetryAfterSeconds = 30
        });
        return new SpotifyRequestCoordinator(options, time);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        while (!condition())
        {
            timeout.Token.ThrowIfCancellationRequested();
            await Task.Yield();
        }
    }
}
