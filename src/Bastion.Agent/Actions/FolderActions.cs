using System.Text.Json;
using Bastion.Agent.Channels;
using Bastion.Shared;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>Zeigt nur die Namen der Ordner auf dem Gerät (ab Agent 0.77.0), damit sich im Browser einer auswählen lässt.</summary>
public static class FolderActions
{
    public const int Max = 2000;

    public static AgentActionResult List(IReadOnlyDictionary<string, string> args)
    {
        var path = args.GetValueOrDefault("path")?.Trim() ?? "";
        if (path.Length == 0 && OperatingSystem.IsWindows())
        {
            var drives = FilesChannel.Drives().Select(d => new FolderEntryDto(d.Name, d.Name, false, string.IsNullOrWhiteSpace(d.Label) ? null : CleanText.Of(d.Label))).ToList();
            return Reply(new("", null, drives));
        }
        if (path.Length == 0) path = "/";
        // Nur eigene Laufwerke: Ein Netzwerkpfad würde den Dienst zu einer Anmeldung auf einem fremden Rechner bewegen.
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)) return new(false, "Diesen Pfad gibt es auf dem Gerät nicht.");
        path = Path.GetFullPath(path);
        var dir = new DirectoryInfo(path);
        if (!dir.Exists) return new(false, "Diesen Ordner gibt es auf dem Gerät nicht.");
        var list = new List<FolderEntryDto>();
        try
        {
            foreach (var d in dir.EnumerateDirectories("*", new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0 }))
            {
                // Verknüpfte Ordner verfolgt auch der Scan nicht.
                if (d.LinkTarget is not null) continue;
                var hidden = d.Name.StartsWith('.') || (d.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;
                list.Add(new(d.Name, d.FullName, hidden, null));
                if (list.Count > Max) break;
            }
        }
        catch (UnauthorizedAccessException) { return new(false, "Auf diesen Ordner darf auch der Agent nicht zugreifen."); }
        catch (IOException ex) { return new(false, $"Der Ordner lässt sich nicht lesen: {ex.Message}"); }
        var parent = dir.Parent?.FullName ?? (OperatingSystem.IsWindows() ? "" : null);
        return Reply(new(path, parent, list.Take(Max).OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList(), list.Count > Max));
    }

    private static AgentActionResult Reply(FolderListDto list) => new(true, "", JsonSerializer.Serialize(list, JsonSerializerOptions.Web));
}
