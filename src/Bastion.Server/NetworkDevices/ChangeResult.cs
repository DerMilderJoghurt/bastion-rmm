namespace Bastion.Server.NetworkDevices;

/// <summary>Ergebnis einer Änderung an einem Router oder einer Firewall.</summary>
/// <param name="State">done, failed oder waiting (noch nicht entschieden, eine Frist läuft).</param>
/// <param name="What">In Worten für das Protokoll, null = es wurde nichts versucht.</param>
public sealed record ChangeResult(string State, string Message, string? What = null, string? Output = null, string? NewId = null)
{
    public const string Done = "done", Failed = "failed", Waits = "waiting";
    public static ChangeResult No(string message) => new(Failed, message);
    public string? Error => State == Done ? null : Message;
}
