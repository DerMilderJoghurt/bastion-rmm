namespace Bastion.Server.Pages.Shared;

/// <summary>Angaben für _MaintenanceDialog: Kennung des Dialogs, Ziel des Formulars, Text und ob schon eine eigene Wartung läuft. Der Zeitpunkt richtet sich nach Zone.</summary>
public sealed record MaintenanceDialog(string Id, string Action, string Text, string? Note, bool Active, Bastion.Server.Assignments.ScheduleZone Zone);
