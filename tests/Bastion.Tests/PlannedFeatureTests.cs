using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Bastion.Tests;

/// <summary>Geplante Funktionen bleiben blass in den Menüs stehen und sagen beim Darüberfahren, dass sie noch folgen. Wird eine gebaut, bekommt sie ihre Adresse und fällt hier heraus.</summary>
public sealed partial class PlannedFeatureTests
{
    [Fact]
    public void Planned_features_stay_in_the_sidebar()
    {
        var layout = Read("Shared", "_Layout.cshtml");
        Assert.Equal(["Workflows", "Bibliothek", "Berichte"], Planned().Matches(layout).Select(m => m.Groups[1].Value));
        Assert.Contains("data-tip=\"@item.Title folgt in einer späteren Version\"", layout, StringComparison.Ordinal);
    }

    /// <summary>Skripte als Job kommen mit der Bibliothek.</summary>
    [Fact]
    public void Scripts_stay_in_the_job_form()
        => Assert.Equal(["powershell", "bash"], Bastion.Server.Jobs.JobKinds.All.Where(k => k.Soon).Select(k => k.Key));

    private static string Read(string folder, string file, [CallerFilePath] string here = "")
        => File.ReadAllText(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "Bastion.Server", "Pages", folder, file));

    [GeneratedRegex("new\\(\"([^\"]+)\", null, ")]
    private static partial Regex Planned();
}
