namespace Bastion.Shared.Contracts;

/// <summary>Was der Bereich „Übersicht“ im Agent-Fenster zeigt. Was null ist, hat die IT ausgeschaltet.</summary>
/// <param name="Report">„Problem melden“ ist möglich: eingeschaltet, und der Chat ist für dieses Gerät an.</param>
/// <param name="Photo">Dazu darf ein Bildschirmfoto mit. Aufgenommen wird es nur, wenn der Benutzer es will, und er sieht es vorher.</param>
/// <param name="Quiet">„Bitte nicht stören“ ist erlaubt. Wie lange, weiß nur der Agent.</param>
public sealed record WindowHomeDto(IReadOnlyList<WindowLightDto>? Lights, IReadOnlyList<WindowNoteDto>? Notes, IReadOnlyList<WindowLinkDto>? Links, bool Report, bool Photo, WindowRestartDto? Restart, bool Quiet);

/// <summary>Eine Zeile der Ampel. Den Satz dazu bildet das Fenster in seiner Sprache.</summary>
/// <param name="Key">backup, antivirus, updates oder disk.</param>
/// <param name="State">ok, warn, bad oder none (nichts bekannt).</param>
/// <param name="Code">Was los ist, siehe <see cref="WindowLights"/>.</param>
/// <param name="Value">Name des Virenschutzes, Anzahl der Updates oder freie Bytes.</param>
public sealed record WindowLightDto(string Key, string State, string Code, string? Value = null, DateTimeOffset? At = null);

public static class WindowLights
{
    public const string Ok = "ok", Warn = "warn", Bad = "bad", None = "none";
    public const string Backup = "backup", Antivirus = "antivirus", Updates = "updates", Disk = "disk";
    public const string Good = "good", Late = "late", Failed = "failed", Partial = "partial", Off = "off", Outdated = "outdated", Pending = "pending", Reboot = "reboot", Low = "low";
}

/// <summary>Hinweis der IT, für alle oder einen Kunden.</summary>
/// <param name="Level">info oder warn.</param>
public sealed record WindowNoteDto(Guid Id, string Title, string Text, string Level, DateTimeOffset FromUtc);

/// <param name="Url">http, https, mailto oder tel, etwas anderes öffnet das Fenster nie.</param>
public sealed record WindowLinkDto(Guid Id, string Label, string Url);

/// <param name="Planned">Für dann ist ein Neustart geplant.</param>
/// <param name="Mine">Dieser Benutzer hat ihn geplant und darf ihn absagen.</param>
/// <param name="Needed">Installierte Updates warten auf einen Neustart.</param>
public sealed record WindowRestartDto(DateTimeOffset? Planned, bool Mine, bool Needed);
