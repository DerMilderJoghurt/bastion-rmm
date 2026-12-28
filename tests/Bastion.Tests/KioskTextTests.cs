using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Languages;
using Bastion.Server.Packages;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Alles, was der Server im Kiosk meldet, zeigt Bastion Connect auch auf Englisch (ab 0.107.1).</summary>
public sealed partial class KioskTextTests
{
    [GeneratedRegex("""^\s*("(?:[^"\\]|\\.)*"):\s+("(?:[^"\\]|\\.)*"),$""", RegexOptions.Multiline)] private static partial Regex Line();

    [Fact]
    public void Jede_Meldung_im_Kiosk_gibt_es_auf_Englisch()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "BastionRmm.slnx"))) dir = dir.Parent;
        var known = Line().Matches(File.ReadAllText(Path.Combine(dir.FullName, "src", "Bastion.Connect", "kiosk_text.go")).ReplaceLineEndings("\n"))
            .ToDictionary(m => JsonSerializer.Deserialize<string>(m.Groups[1].Value)!, m => JsonSerializer.Deserialize<string>(m.Groups[2].Value)!);
        // „Unknown“, „Failed“ und das leere Feld zeigt der Kiosk nie.
        string[] expected = [.. InstallCauses.All.Values.Where(c => c.Key is not (InstallCauses.Unknown or InstallCauses.Failed or "field")).Select(c => c.Text), PackageKiosk.NotDone, PackageKiosk.TooMany];
        Assert.Equal(expected.Order(), known.Keys.Order());
        var english = new LanguageStore().Find("en")!;
        Assert.All(known, pair => Assert.Equal(english.Say(pair.Key), pair.Value));
    }
}
