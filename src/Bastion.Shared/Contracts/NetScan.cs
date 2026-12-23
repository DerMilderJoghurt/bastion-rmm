namespace Bastion.Shared.Contracts;

/// <summary>Stand oder Ergebnis eines Netzwerkscans (ab 0.61.2).</summary>
/// <param name="FinishedUtc">null = läuft noch.</param>
/// <param name="Limited">Das Netz ist größer, durchsucht wurden nur die Adressen um das Gerät herum.</param>
public sealed record NetScanDto(string Id, DateTimeOffset StartedUtc, DateTimeOffset? FinishedUtc, int Percent, IReadOnlyList<string> Networks, bool Limited,
    IReadOnlyList<NetScanHostDto> Hosts, string? Error = null);

/// <param name="Mac">Fehlt, wenn das Gerät nur über einen Router antwortet.</param>
/// <param name="Ports">Offene TCP-Ports aus der Liste, die der Server mitgibt.</param>
/// <param name="Self">Das Gerät, das den Scan ausführt.</param>
public sealed record NetScanHostDto(string Ip, string? Mac, string? Name, IReadOnlyList<int> Ports, bool Self = false, bool Gateway = false);
