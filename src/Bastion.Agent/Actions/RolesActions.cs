using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>Installierte Rollen, Rollendienste und Features (Windows Server per Get-WindowsFeature).</summary>
public static class RolesActions
{
    private const string Script = """
        Import-Module ServerManager
        $list = foreach ($f in Get-WindowsFeature | Where-Object Installed) {
            [pscustomobject]@{ name = $f.Name; displayName = $f.DisplayName; type = [string]$f.FeatureType; parent = $f.Parent }
        }
        ConvertTo-Json -InputObject @($list) -Compress
        """;

    public static async Task<AgentActionResult> ListAsync()
    {
        if (!OperatingSystem.IsWindows()) return new AgentActionResult(false, "Rollen und Features gibt es nur unter Windows Server.");
        var r = await PowerShellRunner.RunAsync(Script, timeout: TimeSpan.FromSeconds(90));
        if (r.ExitCode != 0) return new AgentActionResult(false, r.Error.Length > 0 ? r.Error : "Get-WindowsFeature ist hier nicht verfügbar.");
        var list = Parse(r.Output);
        return new AgentActionResult(true, $"{list.Count} Rollen und Features", JsonSerializer.Serialize(list, JsonSerializerOptions.Web));
    }

    internal static List<RoleDto> Parse(string json)
    {
        var raw = JsonSerializer.Deserialize<List<RawRole>>(string.IsNullOrWhiteSpace(json) ? "[]" : json, JsonSerializerOptions.Web) ?? [];
        return raw.Where(r => !string.IsNullOrEmpty(r.Name)).Select(r => new RoleDto(r.Name!, r.DisplayName ?? r.Name!, r.Type switch
        {
            "Role" => "role",
            "Role Service" or "RoleService" => "roleservice",
            _ => "feature",
        }, string.IsNullOrEmpty(r.Parent) ? null : r.Parent)).ToList();
    }

    private sealed record RawRole(string? Name, string? DisplayName, string? Type, string? Parent);
}
