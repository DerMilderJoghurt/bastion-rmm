namespace Bastion.Server.Data;

/// <summary>Globale Einstellung als Schlüssel und Wert (ab 0.47.0). Fehlt ein Schlüssel, gilt der Standard im Code.</summary>
public sealed class SettingEntity
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
}
