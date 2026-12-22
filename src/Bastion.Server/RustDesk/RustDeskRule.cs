using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Data;

namespace Bastion.Server.RustDesk;

/// <summary>Regel für RustDesk, einmal global und wahlweise eigene je Kunde (ab 0.62.0). Ohne Regel ist es aus.</summary>
public sealed partial record RustDeskRule
{
    public const string Ask = "ask", Unattended = "unattended", Off = "off";

    public bool Enabled { get; init; }
    /// <summary>Öffentlicher Server von RustDesk statt eines eigenen.</summary>
    public bool Official { get; init; }
    public string Host { get; init; } = "";
    /// <summary>Öffentlicher Schlüssel des eigenen Servers (Inhalt von id_ed25519.pub).</summary>
    public string Key { get; init; } = "";
    /// <summary>Zugriff auf Workstations und Macs.</summary>
    public string Access { get; init; } = Ask;
    public string ServerAccess { get; init; } = Ask;

    [GeneratedRegex(@"^(?=.{1,253}(:|$))[A-Za-z0-9]([A-Za-z0-9-]*[A-Za-z0-9])?(\.[A-Za-z0-9]([A-Za-z0-9-]*[A-Za-z0-9])?)*(:[0-9]{1,5})?$")]
    private static partial Regex HostPattern();

    public static bool IsHost(string value) => HostPattern().IsMatch(value) && (!value.Contains(':') || int.Parse(value[(value.IndexOf(':') + 1)..]) is > 0 and <= 65535);
    public static bool IsKey(string value) => Convert.TryFromBase64String(value, new byte[64], out var length) && length == 32;

    /// <summary>Lässt sich mit dieser Regel ein Gerät einrichten?</summary>
    public bool Complete => Official || IsHost(Host) && IsKey(Key);

    public static RustDeskRule? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<RustDeskRule>(json, JsonSerializerOptions.Web)?.Clean(); }
        catch (JsonException) { return null; }
    }

    public RustDeskRule Clean() => this with
    {
        Host = (Host ?? "").Trim(), Key = (Key ?? "").Trim(), Access = Access == Unattended ? Unattended : Ask, ServerAccess = ServerAccess == Unattended ? Unattended : Ask,
    };

    public string ToJson() => JsonSerializer.Serialize(Clean(), JsonSerializerOptions.Web);

    /// <summary>Was für ein Gerät gilt: ask, unattended oder off. Die Einstellung am Gerät geht vor, auch wenn RustDesk sonst aus ist.</summary>
    public string AccessFor(AgentEntity agent, string? own)
    {
        if (own is Ask or Unattended or Off) return own;
        return !Enabled ? Off : agent.EffectiveDeviceType == "Server" ? ServerAccess : Access;
    }

    public static string Label(string access) => access switch { Ask => "Mit Abfrage", Unattended => "Unbeaufsichtigt", _ => "Aus" };

    public string Describe() => $"{(Enabled ? "ein" : "aus")}, {(Official ? "offizieller Server" : Host.Length > 0 ? "eigener Server " + Host : "eigener Server fehlt")}, Workstations: {Label(Access)}, Server: {Label(ServerAccess)}";
}
