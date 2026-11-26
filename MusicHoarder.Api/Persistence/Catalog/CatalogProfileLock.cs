using System.Text.Json.Serialization;

namespace MusicHoarder.Api.Persistence;

/// <summary>Which scalar field of a library profile a <see cref="CatalogProfileLock"/> overrides. Stored; append only.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CatalogProfileLockField>))]
public enum CatalogProfileLockField
{
    Profile = 0,
    Country = 1,
    RealName = 2,
    Image = 3,
}

/// <summary>A private scalar override, applied after shared provider selection.</summary>
public sealed class CatalogProfileLock
{
    public Guid OwnerUserId { get; set; }
    public CatalogEntityKind EntityKind { get; set; }
    public int EntityId { get; set; }
    public CatalogProfileLockField Field { get; set; }
    public string Value { get; set; } = string.Empty;
    public long Revision { get; set; }
}
