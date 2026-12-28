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
        Assert.Equal(["Jobs", "Workflows", "Bibliothek", "Berichte"], Planned().Matches(layout).Select(m => m.Groups[1].Value));
        Assert.Contains("data-tip=\"@item.Title folgt in einer späteren Version\"", layout, StringComparison.Ordinal);
    }

    [Fact]
    public void A_new_job_stays_in_the_device_menu()
        => Assert.Contains("disabled data-tip=\"Folgt mit Jobs und Skripten\"", Read("Devices", "Details.cshtml"), StringComparison.Ordinal);

    private static string Read(string folder, string file, [CallerFilePath] string here = "")
        => File.ReadAllText(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "Bastion.Server", "Pages", folder, file));

    [GeneratedRegex("new\\(\"([^\"]+)\", null, ")]
    private static partial Regex Planned();
}
