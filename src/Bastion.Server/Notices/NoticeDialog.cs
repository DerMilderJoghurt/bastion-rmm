namespace Bastion.Server.Notices;

/// <summary>Angaben für den Dialog „Nachricht an Benutzer“ (Pages/Shared/_NoticeDialog.cshtml).</summary>
/// <param name="Customer">An alle Geräte des Kunden statt an ein Gerät.</param>
public sealed record NoticeDialog(Guid Id, bool Customer, int Online, int Total, IReadOnlyList<(Guid Id, string Name)> Sites)
{
    public static NoticeDialog ForDevice(Guid id, bool online) => new(id, false, online ? 1 : 0, 1, []);
}
