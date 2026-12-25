namespace Bastion.Server.Data;

/// <summary>Ein Favorit eines Benutzers (ab 0.76.1).</summary>
public sealed class FavoriteEntity
{
    public Guid UserId { get; set; }
    /// <summary>Eine der Arten aus <see cref="Favorites.FavoriteKinds"/>.</summary>
    public required string Kind { get; set; }
    public Guid TargetId { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
}
