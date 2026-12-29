namespace Bastion.Shared.Contracts;

/// <summary>Auftrag „Alle SNMP-Werte lesen“ (ab Agent 0.78.0).</summary>
/// <param name="Id">Dieser Lauf. Der Server nimmt nur Teile an, deren Lauf er kennt.</param>
/// <param name="Device">Netzwerkgerät in Bastion.</param>
/// <param name="Max">Höchstens so viele Werte.</param>
/// <param name="Vendor">Auch den Zweig der Hersteller (1.3.6.1.4.1) lesen.</param>
/// <param name="Roots">Nur diese Nummern und was darunter steht, in dieser Reihenfolge (ab Agent 0.106.0). Ältere Agents lesen trotzdem alles.</param>
/// <param name="TimeoutMs">So lange wartet der erste Versuch, jeder weitere entsprechend länger. 0 = wie bisher.</param>
/// <param name="Retries">So oft fragt der Agent nach dem ersten Versuch noch einmal.</param>
public sealed record SnmpWalkOrder(Guid Id, Guid Device, string Host, SnmpAccess Access, int Max, bool Vendor, IReadOnlyList<string>? Roots = null, int TimeoutMs = 0, int Retries = 1);

/// <param name="Type">Siehe <see cref="SnmpTypes"/>.</param>
public sealed record SnmpValueDto(string Oid, string Type, string Value);

/// <summary>Ein Teil des Ergebnisses. Der letzte sagt, wie es ausging.</summary>
/// <param name="Limited">Die Höchstzahl ist erreicht, es fehlen Werte.</param>
/// <param name="Error">Warum der Lauf vorzeitig endete. Was bis dahin da war, zählt trotzdem.</param>
public sealed record SnmpWalkPart(Guid Id, Guid Device, IReadOnlyList<SnmpValueDto> Values, bool Finished = false, bool Limited = false, string? Error = null);

public static class SnmpTypes
{
    public const string Integer = "int", Gauge = "gauge", Counter = "counter", Counter64 = "counter64", Ticks = "ticks", Text = "text", Hex = "hex", Oid = "oid", Address = "ip";
    /// <summary>Längere Werte werden gekürzt und enden mit „…“.</summary>
    public const int MaxValue = 1000, MaxOid = 512;
    /// <summary>Mehr als <see cref="FormerMaxCount"/> liest ein Agent ab 0.82.0.</summary>
    public const int DefaultCount = 100_000, MinCount = 100, MaxCount = 100_000, FormerMaxCount = 50_000;
    public static readonly int[] Counts = [5000, 10_000, 25_000, FormerMaxCount, MaxCount];
    public static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(10);
}
