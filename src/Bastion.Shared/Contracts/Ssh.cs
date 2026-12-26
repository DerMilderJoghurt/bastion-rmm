using System.IO.Compression;
using System.Text.Json;

namespace Bastion.Shared.Contracts;

/// <summary>Zugang per SSH zu einem Gerät ohne Agent (ab Agent 0.87.0). Der Agent merkt sich nichts davon, der Server schickt ihn mit jedem Auftrag mit.</summary>
/// <param name="PrivateKey">Privater Schlüssel im Format von OpenSSH oder PEM. Er wird zuerst versucht, danach das Kennwort.</param>
/// <param name="Passphrase">Kennwort des Schlüssels.</param>
/// <param name="HostKey">Bekannter Schlüssel des Geräts als „Art SHA256:Fingerabdruck“. Weicht er ab, bricht der Agent vor der Anmeldung ab. null = noch keiner bekannt.</param>
/// <param name="OldMethods">Auch Verfahren zulassen, die als unsicher gelten. Manche alten Switches können nichts anderes.</param>
public sealed record SshAccess(int Port, string User, string? Password = null, string? PrivateKey = null, string? Passphrase = null, string? HostKey = null, bool OldMethods = false);

/// <summary>Mehrere Schritte in einer Anmeldung. Enthält Zugangsdaten und Befehle, beides darf nie ins Log.</summary>
/// <param name="Terminal">Die Befehle nacheinander in ein Terminal schreiben, statt jeden einzeln auszuführen. Viele Switches können nur das.</param>
public sealed record SshOrder(string Host, SshAccess Access, IReadOnlyList<SshStep> Steps, bool Terminal = false);

/// <param name="Kind">Siehe <see cref="SshSteps"/>.</param>
/// <param name="Text">Befehl oder Pfad der Datei am Gerät.</param>
/// <param name="Seconds">Zeitgrenze dieses Schritts.</param>
/// <param name="MaxBytes">So viel Ausgabe wird höchstens übernommen.</param>
/// <param name="MayDrop">Die Verbindung darf dabei abreißen, etwa bei einem Neustart.</param>
/// <param name="File">Kennung der Datei am Server, siehe <see cref="SshSteps.FilePath"/>.</param>
/// <param name="Sha256">Bei <see cref="SshSteps.Put"/>: erwartete Prüfsumme.</param>
public sealed record SshStep(string Kind, string Text, int Seconds = SshSteps.DefaultSeconds, int MaxBytes = SshSteps.DefaultBytes, bool MayDrop = false, Guid? File = null, string? Sha256 = null)
{
    public static SshStep Run(string command, int seconds = SshSteps.DefaultSeconds, int maxBytes = SshSteps.DefaultBytes, bool mayDrop = false) => new(SshSteps.Run, command, seconds, maxBytes, mayDrop);
}

public static class SshSteps
{
    /// <summary>Befehl ausführen, Datei vom Gerät holen, Datei zum Gerät schicken (beides über SFTP).</summary>
    public const string Run = "run", Get = "get", Put = "put";
    public const int DefaultPort = 22, DefaultSeconds = 15, MaxSeconds = 180, MaxSteps = 120;
    public const int DefaultBytes = 256 * 1024, MaxBytes = 4 * 1024 * 1024;
    /// <summary>Alle Ausgaben eines Auftrags zusammen. Mehr passt nicht in eine Antwort.</summary>
    public const int MaxTotal = 5 * 1024 * 1024;
    public const long MaxFile = 64L * 1024 * 1024;
    /// <summary>Der Agent holt hier eine Datei mit GET ab oder liefert sie mit POST. Dahinter steht ihre Kennung.</summary>
    public const string FilePath = "/api/agent/ssh/";
}

/// <param name="State">Siehe <see cref="SshStates"/>.</param>
/// <param name="HostKey">Schlüssel, den das Gerät gezeigt hat, auch wenn er nicht passt. null = so weit kam es nicht.</param>
/// <param name="Software">Womit sich das Gerät meldet, etwa „SSH-2.0-OpenSSH_9.9“.</param>
/// <param name="Results">Ergebnisse der Schritte in ihrer Reihenfolge. Nach einem Abbruch fehlen die übrigen.</param>
/// <param name="Banner">Bei <see cref="SshOrder.Terminal"/>: was das Gerät nach der Anmeldung von selbst schreibt, samt Eingabezeile.</param>
public sealed record SshAnswer(string State, string Message, string? Ip, string? HostKey, string? Software, IReadOnlyList<SshStepResult> Results, string? Banner = null)
{
    /// <summary>JSON, mit gzip gepackt, als Base64. Ausgaben voller Zeilenumbrüche und Sonderzeichen passen sonst nicht in eine Nachricht.</summary>
    public string Pack()
    {
        using var packed = new MemoryStream();
        using (var zip = new GZipStream(packed, CompressionLevel.Fastest)) JsonSerializer.Serialize(zip, this);
        return Convert.ToBase64String(packed.ToArray());
    }

    /// <summary>null, wenn der Text keine Antwort ist oder ausgepackt zu groß wird.</summary>
    public static SshAnswer? Unpack(string? text)
    {
        try
        {
            using var zip = new GZipStream(new MemoryStream(Convert.FromBase64String(text ?? "")), CompressionMode.Decompress);
            using var plain = new MemoryStream();
            var buffer = new byte[81920];
            for (int n; (n = zip.Read(buffer)) > 0; plain.Write(buffer, 0, n)) if (plain.Length > MaxUnpacked) return null;
            return JsonSerializer.Deserialize<SshAnswer>(plain.GetBuffer().AsSpan(0, (int)plain.Length)) is { State: not null, Results: not null } answer ? answer : null;
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or JsonException) { return null; }
    }

    /// <summary>Alle Ausgaben, dazu Platz für die Maskierung in JSON.</summary>
    private const int MaxUnpacked = SshSteps.MaxTotal * 7;
}

/// <param name="Exit">Rückgabewert, null = das Gerät nennt keinen.</param>
/// <param name="Error">Warum der Schritt nicht ging.</param>
/// <param name="Truncated">Es kam mehr, als übernommen wurde.</param>
/// <param name="Sha256">Bei Dateien.</param>
public sealed record SshStepResult(string Output, int? Exit = null, string? Error = null, bool Truncated = false, string? Sha256 = null, long? Size = null);

public static class SshStates
{
    /// <summary>
    /// Verbunden und angemeldet · Name nicht auflösbar · nicht erreichbar · Schlüssel des Geräts weicht ab · Anmeldung abgelehnt · eigener Schlüssel nicht lesbar ·
    /// kein gemeinsames Verfahren · sonst gescheitert · schon das überwachende Gerät konnte nicht fragen (setzt nur der Server).
    /// </summary>
    public const string Ok = "ok", Unresolved = "unresolved", Unreachable = "unreachable", HostKey = "hostkey", Login = "login", Key = "key", Methods = "methods", Failed = "failed", Monitor = "monitor";
}
