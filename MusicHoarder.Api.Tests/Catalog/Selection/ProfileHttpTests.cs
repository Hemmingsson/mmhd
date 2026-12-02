using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using MusicHoarder.Api.Auth;
using MusicHoarder.Api.Auth.Middleware;
using MusicHoarder.Api.Catalog.Ingestion;
using MusicHoarder.Api.Composition;
using MusicHoarder.Api.Discogs;
using MusicHoarder.Api.Endpoints;
using MusicHoarder.Api.Enrichment;
using MusicHoarder.Api.Persistence;
using MusicHoarder.Api.Tests.Catalog.Identity;
using MusicHoarder.Api.Tests.Catalog.Ingestion;
using MusicHoarder.Api.Tests.Persistence;

namespace MusicHoarder.Api.Tests.Catalog.Selection;

public class ProfileHttpTests
{
    [PostgresFact]
    public async Task ConfiguredPortraitAndPrivateLockThroughAuthenticatedRoutes()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var builder = WebApplication.CreateBuilder();
        var root = Path.Combine(Path.GetTempPath(), "profile-http-" + Guid.NewGuid().ToString("N"));
        builder.Configuration["MusicEnricher:SourceDirectory"] = Path.Combine(root, "src");
        builder.Configuration["MusicEnricher:DestinationDirectory"] = Path.Combine(root, "dest");
        builder.Configuration["Auth:OwnerEmail"] = "owner@example.test";
        builder.Configuration["Catalog:ProfileSelection:image"] = "deezer";
        builder.Services.AddMusicHoarderServices();
        builder.Services.RemoveAll<IHostedService>();
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddDbContext<MusicHoarderDbContext>(o => o.UseNpgsql(db.Database.GetConnectionString()));
        builder.Services.AddSingleton<IMusicBrainzWebService>(new FakeMusicBrainz());
        builder.Services.AddSingleton<IDiscogsClient>(new FakeDiscogsClient());
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        app.UseMiddleware<AuthenticationMiddleware>();
        app.UseMiddleware<RequireAuthMiddleware>();
        app.UseMiddleware<DemoReadOnlyMiddleware>();
        app.UseMiddleware<MemberWriteGuardMiddleware>();
        app.MapCatalogEndpoints();
        await app.StartAsync();

        var graph = CatalogTestKit.SeedDiscogsOnlyRelease(db);
        var other = new User { Id = Guid.NewGuid(), Email = "second@example.test", EmailNormalized = "SECOND@EXAMPLE.TEST",
            Role = UserRole.Admin, CreatedAtUtc = DateTime.UtcNow };
        db.Users.Add(other);
        foreach (var owner in new[] { CatalogTestKit.OwnerA, other.Id })
            CatalogTestKit.AddOwnedSong(db, owner, graph.Release, "Track", graph.Artist.DiscogsId);
        var ingestor = new CatalogIngestor(db, TimeProvider.System,
            CatalogIngestionTestKit.Monitor(CatalogIngestionTestKit.Options()));
        const string portrait = "https://example.org/artist.jpg";
        var artist = new DiscogsArtist(graph.Artist.DiscogsId, graph.Artist.Name, Profile: "Shared biography",
            Images: [new("primary", portrait, null, null, 200, 200)]);
        await ingestor.UpsertArtistAsync(new(artist, JsonSerializer.Serialize(artist, DiscogsJson.Options)));
        const string deezerPortrait = "https://example.org/deezer.jpg";
        db.ArtistCatalogLinks.Add(new() { ArtistKey = graph.Artist.NameKey, Status = ArtistCatalogLinkStatus.Linked,
            DeezerArtistId = "77", PictureUrl = deezerPortrait, CheckedAtUtc = DateTime.UtcNow });
        await db.SaveChangesAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var route = "/api/catalog/library-profile?kind=artist&name=" + Uri.EscapeDataString(artist.Name);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync(route)).StatusCode);
        async Task SignIn(Guid owner)
        {
            var session = new Session { Id = Guid.NewGuid(), UserId = owner,
                IssuedAtUtc = DateTime.UtcNow, ExpiresAtUtc = DateTime.UtcNow.AddMinutes(10) };
            db.Sessions.Add(session);
            await db.SaveChangesAsync();
            var cookies = app.Services.GetRequiredService<ISessionCookieService>();
            http.DefaultRequestHeaders.Remove("Cookie");
            http.DefaultRequestHeaders.Add("Cookie", cookies.CookieName + "=" + cookies.Protect(session.Id));
        }

        await SignIn(CatalogTestKit.OwnerA);
        var first = await http.GetFromJsonAsync<JsonElement>(route);
        Assert.Equal(deezerPortrait, first.GetProperty("image").GetString());
        var image = first.GetProperty("selection").GetProperty("image");
        Assert.Equal("deezer", image.GetProperty("source").GetString());
        Assert.Equal("field-preference", image.GetProperty("reason").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await http.PutAsJsonAsync(
            $"/api/catalog/library-profile/artist/{graph.Artist.Id}/locks/country", new { value = "Private country" })).StatusCode);
        var edit = $"/api/catalog/library-profile/artist/{graph.Artist.Id}/locks/profile";
        Assert.Equal(HttpStatusCode.NoContent, (await http.PutAsJsonAsync(edit, new { value = "My biography" })).StatusCode);
        await ingestor.MarkUnavailableAsync(CatalogEntityKind.Artist, artist.Id, "provider timeout");
        var locked = await http.GetFromJsonAsync<JsonElement>(route);
        Assert.Equal("My biography", locked.GetProperty("profile").GetString());
        Assert.True(locked.GetProperty("selection").GetProperty("profile").GetProperty("underlying").GetProperty("stale").GetBoolean());
        await SignIn(other.Id);
        Assert.Equal("Shared biography", (await http.GetFromJsonAsync<JsonElement>(route)).GetProperty("profile").GetString());
    }

    internal const string ProfileLockFixture = """
        CREATE TABLE catalog_profile_locks (
            owner_id uuid NOT NULL, kind text NOT NULL, catalog_id integer NOT NULL,
            field text NOT NULL, value text NOT NULL, revision bigint NOT NULL,
            PRIMARY KEY (owner_id, kind, catalog_id, field))
        """;
}
