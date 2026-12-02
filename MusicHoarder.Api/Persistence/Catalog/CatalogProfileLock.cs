namespace MusicHoarder.Api.Persistence;

/// <summary>A private scalar override, applied after shared provider selection.</summary>
public sealed class CatalogProfileLock
{
    public Guid OwnerId { get; set; }
    public string Kind { get; set; } = "";
    public int CatalogId { get; set; }
    public string Field { get; set; } = "";
    public string Value { get; set; } = "";
    public long Revision { get; set; }
}
