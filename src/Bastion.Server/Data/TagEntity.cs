namespace Bastion.Server.Data;

/// <summary>
/// Ein bekanntes Tag (ab 0.71.0) mit seiner Farbe. Wo es verwendet wird, steht weiter an Kunden, Standorten, Geräten und Zuweisungen.
/// Hier steht es auch dann noch, wenn es gerade niemand hat.
/// </summary>
public sealed class TagEntity
{
    /// <summary>Name in Kleinbuchstaben: „Kasse“ und „kasse“ sind dasselbe Tag.</summary>
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>„#rrggbb“, null = ohne Farbe.</summary>
    public string? Color { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }

    public static string KeyOf(string name) => name.Trim().ToLowerInvariant();
}
