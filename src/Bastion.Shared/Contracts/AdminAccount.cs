namespace Bastion.Shared.Contracts;

/// <summary>Verwaltetes Admin-Konto (ab Agent 0.74.0), Antwort auf <see cref="AgentActions.AdminAccount"/>.</summary>
/// <param name="State">Siehe <see cref="AdminAccountStates"/>.</param>
/// <param name="Changed">Das Kennwort ist gesetzt. Auch bei <see cref="AdminAccountStates.Failed"/> möglich, wenn erst danach etwas schiefging.</param>
/// <param name="LoggedOn">Jemand ist gerade mit dem Konto angemeldet.</param>
/// <param name="Stamp">Kennung des zuletzt gesetzten Kennworts, so wie es das Gerät kennt. Passt sie nicht zum Server, stammt das Gerät aus einer Sicherung.</param>
public sealed record AdminAccountReply(string State, bool Changed = false, bool LoggedOn = false, string? Stamp = null, string? Message = null);

public static class AdminAccountStates
{
    public const string Ok = "ok";
    /// <summary>Domänencontroller: Es gibt keine lokalen Konten, der Wechsel träfe ein Domänenkonto.</summary>
    public const string DomainController = "dc";
    /// <summary>Windows LAPS oder das alte LAPS verwaltet die Kennwörter schon.</summary>
    public const string Laps = "laps";
    /// <summary>Das vorhandene Konto gibt es nicht (mehr).</summary>
    public const string Missing = "missing";
    /// <summary>Dienste, Aufgaben oder die automatische Anmeldung verwenden das Konto.</summary>
    public const string InUse = "inuse";
    public const string Failed = "failed";

    /// <summary>Das Konto, das Bastion selbst anlegt.</summary>
    public const string OwnAccount = "bastion-admin";
}
