namespace Bastion.Server.Pages.Shared;

/// <summary>Angaben für _MaintenanceDialog: Kennung des Dialogs, Ziel des Formulars, Text und ob schon eine eigene Wartung läuft.</summary>
public sealed record MaintenanceDialog(string Id, string Action, string Text, string? Note, bool Active);
