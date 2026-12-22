namespace Bastion.Server.Pages;

/// <summary>Angaben für Shared/_BitLockerDialog.cshtml. Ohne Id gilt der Dialog für das Gerät, das bastionBitLocker.open bekommt.</summary>
public sealed record BitLockerDialog(Guid? Id, string Name, bool Keys, bool Manage, bool Online);
