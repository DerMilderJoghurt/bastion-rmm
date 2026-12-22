namespace Bastion.Shared.Contracts;

/// <summary>Was der Agent mit RustDesk auf dem Gerät tun soll (ab 0.58.0).</summary>
public static class RustDeskMode
{
    /// <summary>Nicht (mehr) über Bastion. Entfernt wird nur, was Bastion selbst installiert hat.</summary>
    public const string Off = "off";
    /// <summary>Deinstallieren, auch wenn es schon vor Bastion da war (ab 0.59.0). Nur nach ausdrücklicher Wahl am Gerät.</summary>
    public const string Remove = "remove";
    /// <summary>Installieren, falls es fehlt, und einrichten.</summary>
    public const string Managed = "managed";
    /// <summary>Ein vorhandenes RustDesk bleibt, wie es ist. Der Agent meldet nur seine ID.</summary>
    public const string Existing = "existing";
}

/// <summary>Stand auf dem Gerät, wie der Agent ihn meldet.</summary>
public static class RustDeskState
{
    public const string Off = "off";
    public const string Installing = "installing";
    /// <summary>Eingerichtet, aber das Passwort nimmt RustDesk erst an, wenn sein Bildschirm-Teil läuft (Linux ohne Anmeldung).</summary>
    public const string Waiting = "waiting";
    public const string Ready = "ready";
    /// <summary>RustDesk war schon da und Bastion hat nichts geändert.</summary>
    public const string Present = "present";
    public const string Unsupported = "unsupported";
    public const string Failed = "failed";

    public static readonly IReadOnlyList<string> All = [Off, Installing, Waiting, Ready, Present, Unsupported, Failed];
}

/// <summary>Installationsdatei des Herstellers. <see cref="Kind"/> ist exe, dmg, deb, rpm oder suse.</summary>
public sealed record RustDeskPackage(string Kind, string Url, string Sha256, long SizeBytes);

/// <param name="Unattended">true = Zugriff mit Passwort, false = der Benutzer am Gerät muss jede Verbindung erlauben.</param>
/// <param name="Host">Eigener RustDesk-Server, null = der öffentliche von RustDesk.</param>
/// <param name="TakeOver">Ein schon vorhandenes RustDesk darf umgestellt werden.</param>
public sealed record RustDeskConfigDto(
    string Mode, bool Unattended = false, string? Host = null, string? Key = null, string? Password = null, bool TakeOver = false,
    string? Version = null, IReadOnlyList<RustDeskPackage>? Packages = null)
{
    /// <summary>Ohne Schlüssel und Passwort, damit beides in keinem Protokoll landet.</summary>
    public override string ToString() => $"RustDesk {Mode}, unbeaufsichtigt: {Unattended}, übernehmen: {TakeOver}";
}

/// <param name="Own">Von Bastion installiert.</param>
public sealed record RustDeskStatusDto(string State, string? Id = null, string? Version = null, bool Own = false, string? Message = null);
