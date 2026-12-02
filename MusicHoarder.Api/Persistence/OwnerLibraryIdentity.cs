namespace MusicHoarder.Api.Persistence;

public sealed class OwnerArtist
{
    public Guid OwnerUserId { get; set; }
    public int Id { get; set; }
    public required string Name { get; set; }
}

public sealed class OwnerAlbum
{
    public Guid OwnerUserId { get; set; }
    public int Id { get; set; }
    public int ArtistId { get; set; }
    public required string Title { get; set; }
}

public sealed class OwnerRelease
{
    public Guid OwnerUserId { get; set; }
    public int Id { get; set; }
    public int AlbumId { get; set; }
    public required string MusicBrainzReleaseId { get; set; }
}

public sealed class OwnerSongIdentity
{
    public Guid OwnerUserId { get; set; }
    public int SongId { get; set; }
    public int? AlbumId { get; set; }
    public int? ReleaseId { get; set; }
}

public sealed class OwnerTrackCredit
{
    public Guid OwnerUserId { get; set; }
    public int SongId { get; set; }
    public int Position { get; set; }
    public int ArtistId { get; set; }
}
