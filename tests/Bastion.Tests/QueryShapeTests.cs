using System.Text.RegularExpressions;

namespace Bastion.Tests;

/// <summary>Datenbankabfragen, die erst im laufenden Betrieb abstürzen.</summary>
public class QueryShapeTests
{
    /// <summary>
    /// ToDictionaryAsync liest erst die Zeilen und wertet seine Ausdrücke danach in Bastion aus. Verknüpftes wie der Kunde eines Standorts ist dann nicht geladen,
    /// „Mehrere Geräte verschieben“ stürzte so ab. Vorher auswählen (Select) oder mitladen (Include).
    /// </summary>
    [Fact]
    public void Dictionaries_do_not_reach_into_unloaded_relations()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "CHANGELOG.md"))) root = root.Parent!;
        var bad = Directory.EnumerateFiles(Path.Combine(root.FullName, "src", "Bastion.Server"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !Regex.IsMatch(f, @"[\\/](bin|obj|Migrations)[\\/]"))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (Where: $"{Path.GetFileName(f)}:{i + 1}", Line: line)))
            .Where(x => Regex.IsMatch(x.Line, @"To(Dictionary|HashSet)Async\([^;]*=>\s*\w+\.(Customer|Site|Agent|User|Device)!?\.") && !x.Line.Contains(".Select(") && !x.Line.Contains(".Include("));
        Assert.Empty(bad.Select(x => x.Where));
    }
}
