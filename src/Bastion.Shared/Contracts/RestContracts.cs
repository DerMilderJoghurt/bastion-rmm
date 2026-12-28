using System.IO.Compression;
using System.Text.Json;

namespace Bastion.Shared.Contracts;

/// <summary>Packt Antworten mit viel Text: JSON, gzip, Base64.</summary>
public static class Zipped
{
    public static string Pack<T>(T value)
    {
        using var packed = new MemoryStream();
        using (var zip = new GZipStream(packed, CompressionLevel.Fastest)) JsonSerializer.Serialize(zip, value);
        return Convert.ToBase64String(packed.ToArray());
    }

    /// <summary>null, wenn der Text nicht passt oder ausgepackt zu groß wird.</summary>
    public static T? Unpack<T>(string? text, int max) where T : class
    {
        try
        {
            using var zip = new GZipStream(new MemoryStream(Convert.FromBase64String(text ?? "")), CompressionMode.Decompress);
            using var plain = new MemoryStream();
            var buffer = new byte[81920];
            for (int n; (n = zip.Read(buffer)) > 0; plain.Write(buffer, 0, n)) if (plain.Length > max) return null;
            return JsonSerializer.Deserialize<T>(plain.GetBuffer().AsSpan(0, (int)plain.Length));
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or JsonException) { return null; }
    }
}

/// <summary>Zugang zur REST-Schnittstelle eines Geräts ohne Agent, etwa RouterOS (ab Agent 0.87.0).</summary>
/// <param name="Tls">https statt http.</param>
/// <param name="Certificate">Bekannter Fingerabdruck (SHA-256) des Zertifikats. Weicht er ab, bricht der Agent vor der Anmeldung ab. null = noch keiner bekannt.</param>
/// <param name="Soap">Gesetzt = SOAP statt REST, etwa bei VMware (ab Agent 0.98.0): Kopfzeile „SOAPAction“. Angemeldet wird mit einem eigenen Aufruf, die Sitzung hält der Agent nur für diesen Auftrag.</param>
public sealed record RestAccess(bool Tls, int Port, string User, string? Password = null, string? Certificate = null, string? Soap = null);

/// <summary>Mehrere Aufrufe nacheinander. Enthält Zugangsdaten, darf nie ins Log.</summary>
public sealed record RestOrder(string Host, RestAccess Access, IReadOnlyList<RestCall> Calls);

/// <param name="Path">Beginnt immer mit <see cref="RestCalls.Prefix"/>, bei SOAP ist es <see cref="RestCalls.SoapPath"/>.</param>
/// <param name="Body">JSON, bei SOAP XML, oder null.</param>
/// <param name="MayDrop">Die Verbindung darf dabei abreißen, etwa bei einem Neustart.</param>
/// <param name="Must">Antwortet das Gerät darauf mit einem Fehler, entfallen die übrigen Aufrufe, etwa nach einer abgelehnten Anmeldung.</param>
public sealed record RestCall(string Method, string Path, string? Body = null, int Seconds = RestCalls.DefaultSeconds, int MaxBytes = RestCalls.DefaultBytes, bool MayDrop = false, bool Must = false);

public static class RestCalls
{
    public const string Prefix = "/rest/", SoapPath = "/sdk";
    /// <summary>RouterOS bricht jeden Aufruf nach 60 Sekunden ab.</summary>
    public const int DefaultSeconds = 20, MaxSeconds = 70, MaxCalls = 80, DefaultBytes = 1024 * 1024, MaxBytes = 4 * 1024 * 1024, MaxTotal = 8 * 1024 * 1024;
    /// <summary>Ein vCenter mit vielen VMs antwortet mit viel Text.</summary>
    public const int SoapMaxBytes = 16 * 1024 * 1024, SoapMaxTotal = 32 * 1024 * 1024;
}

/// <param name="State">Siehe <see cref="SshStates"/>. „hostkey“ heißt hier: anderes Zertifikat.</param>
/// <param name="Certificate">Fingerabdruck, den das Gerät gezeigt hat.</param>
public sealed record RestAnswer(string State, string Message, string? Ip, string? Certificate, IReadOnlyList<RestResult> Results);

/// <param name="Status">HTTP-Status, 0 = keine Antwort.</param>
/// <param name="Error">Warum der Aufruf nicht ging. Antworten mit Fehlerstatus haben keinen, dort steht der Grund in <see cref="Body"/>.</param>
public sealed record RestResult(int Status, string Body, string? Error = null, bool Truncated = false);

/// <summary>Was der Empfänger für NetFlow und IPFIX seit der letzten Frage gesammelt hat (ab Agent 0.87.0). Der Server wertet es aus.</summary>
/// <param name="Dropped">Pakete, für die kein Platz mehr war.</param>
/// <param name="Error">Warum nicht gelauscht wird, etwa weil ein anderes Programm den Port belegt.</param>
public sealed record FlowAnswer(IReadOnlyList<FlowPacket> Packets, long Dropped = 0, string? Error = null);

/// <param name="Data">Base64.</param>
public sealed record FlowPacket(string From, long AtUnix, string Data);

public static class FlowLimits
{
    public const int DefaultPort = 2055, TrapPort = 162, MaxBytes = 6 * 1024 * 1024;
    /// <summary>Port, an dem der Agent auf einer OPNsense den Verkehr der Firewall selbst empfängt. 2055 und 2056 belegt sie schon.</summary>
    public const int FirewallPort = 2057;
}
