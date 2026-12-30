using System.Text.RegularExpressions;
using Xunit;

namespace Bastion.Tests;

/// <summary>Mit einem festen action setzt ASP.NET den Sicherheitsschlüssel nicht von selbst in das Formular. Fehlt er, lehnt Bastion jedes Speichern ab.</summary>
public class FormTokenTests
{
    [Fact]
    public void Jedes_Formular_mit_fester_Adresse_hat_einen_Sicherheitsschluessel()
    {
        var root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root, "src", "Bastion.Server"))) root = Path.GetDirectoryName(root)!;
        var bad = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src/Bastion.Server/Pages"), "*.cshtml", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            foreach (Match m in Regex.Matches(text, "<form method=\"post\"[^\n]*?\\saction=\"(?<to>[^\"]+)\"[^\n]*"))
            {
                if (m.Groups["to"].Value == "/logout" || m.Value.Contains("asp-antiforgery")) continue;
                var end = text.IndexOf("</form>", m.Index, StringComparison.Ordinal);
                if (!text[m.Index..end].Contains("AntiForgeryToken()")) bad.Add($"{Path.GetFileName(file)}: {m.Groups["to"].Value}");
            }
        }
        Assert.Empty(bad);
    }
}
