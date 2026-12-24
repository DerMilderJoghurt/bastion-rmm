namespace Bastion.Shared.Contracts;

/// <summary>Gegenstellen für den Speedtest.</summary>
public static class SpeedTestTargets
{
    /// <summary>Der eigene Bastion-Server. Misst nur bis dorthin, dafür erfährt niemand sonst davon.</summary>
    public const string Server = "server";
    /// <summary>Measurement Lab: offene Messserver im Internet. Veröffentlicht jede Messung samt IP-Adresse.</summary>
    public const string MLab = "mlab";

    public static bool IsKnown(string? target) => target is Server or MLab;

    /// <summary>Verbindungen bei „Mehrfach“. „Einzeln“ zeigt, was ein einzelner Download schafft, „Mehrfach“, was die ganze Leitung hergibt.</summary>
    public const int Streams = 4;

    /// <summary>So lange läuft jede Richtung höchstens.</summary>
    public static readonly TimeSpan Duration = TimeSpan.FromSeconds(10);
}

/// <summary>Stand oder Ergebnis eines Speedtests (ab Agent 0.71.0).</summary>
/// <param name="FinishedUtc">null = läuft noch.</param>
/// <param name="Phase">connect, download oder upload.</param>
/// <param name="Down">Bit pro Sekunde, während der Messung der bisherige Schnitt.</param>
/// <param name="BytesDown">Was die Messung wirklich verbraucht hat.</param>
/// <param name="Streams">Verbindungen zugleich, 1 = einzeln (ab Agent 0.72.0).</param>
/// <param name="Cancelled">Jemand hat den Test in Bastion abgebrochen (ab Agent 0.76.0). Messwerte gibt es dann keine.</param>
/// <param name="Place">Ort des Messservers, z. B. „Frankfurt, DE“.</param>
public sealed record SpeedTestDto(string Id, string Target, DateTimeOffset StartedUtc, DateTimeOffset? FinishedUtc = null, string Phase = "connect", int Percent = 0,
    long? Down = null, long? Up = null, double? LatencyMs = null, long BytesDown = 0, long BytesUp = 0, string? Place = null, string? Error = null, int Streams = 0, bool Cancelled = false);

/// <summary>Was der Server beim Hochladen gezählt hat.</summary>
public sealed record SpeedTestUploadDto(long Bytes, double Seconds);
