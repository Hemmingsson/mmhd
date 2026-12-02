using Microsoft.EntityFrameworkCore;
using MusicHoarder.Api.Persistence;

namespace MusicHoarder.Api.Library;

internal sealed class OwnerAlbumRead
{
    public int SongId { get; init; }
    public required string Title { get; init; }
    public required string Artist { get; init; }
    public string? Release { get; init; }

    internal static IQueryable<OwnerAlbumRead> Query(MusicHoarderDbContext db) =>
        from link in db.Set<OwnerSongIdentity>()
        join album in db.Set<OwnerAlbum>() on link.AlbumId equals album.Id
        join artist in db.Set<OwnerArtist>() on album.ArtistId equals artist.Id
        join release in db.Set<OwnerRelease>() on link.ReleaseId equals release.Id into editions
        from edition in editions.DefaultIfEmpty()
        select new OwnerAlbumRead { SongId = link.SongId, Title = album.Title, Artist = artist.Name,
            Release = edition == null ? null : edition.MusicBrainzReleaseId };
}
