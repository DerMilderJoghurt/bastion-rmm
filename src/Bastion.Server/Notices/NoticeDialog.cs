namespace Bastion.Server.Notices;

/// <summary>Angaben für den Dialog „Nachricht an Benutzer“ (Pages/Shared/_NoticeDialog.cshtml).</summary>
/// <param name="Customer">An alle Geräte des Kunden statt an ein Gerät.</param>
public sealed record NoticeDialog(Guid Id, bool Customer, int Online, int Total, IReadOnlyList<(Guid Id, string Name)> Sites)
{
    /// <summary>An die in der Geräteliste markierten Geräte (ab 0.70.2). Welche das sind, setzt das Skript beim Öffnen.</summary>
    public bool List { get; private init; }

    public static NoticeDialog ForList() => new(Guid.Empty, true, 1, 0, []) { List = true };
    public static NoticeDialog ForDevice(Guid id, bool online) => new(id, false, online ? 1 : 0, 1, []);
}
