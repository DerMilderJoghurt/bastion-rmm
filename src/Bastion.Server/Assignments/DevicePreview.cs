namespace Bastion.Server.Assignments;

/// <summary>Überschrift, Erklärung und Platzhalter der Suche für Pages/Shared/_DevicePreview.cshtml. Wer nichts ändern darf, sieht nur die betroffenen Geräte.</summary>
public sealed record DevicePreview(string Title, string About, string Search, bool CanEdit);
