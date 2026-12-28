using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using Bastion.Server.Packages;
using Bastion.Shared.Contracts;

namespace Bastion.Server.OwnPackages;

/// <summary>Erkennt an der Datei, welches Installationsprogramm es ist, und liest Name, Version und Hersteller. Die Datei wird nur gelesen, nie gestartet.</summary>
public static partial class InstallerReader
{
    /// <param name="file">Muss Positionen anspringen können.</param>
    /// <returns>null, wenn es weder MSI noch EXE ist.</returns>
    public static InstallerFacts? Read(Stream file, ILogger? logger = null)
    {
        file.Position = 0;
        var head = new byte[8];
        var n = file.ReadAtLeast(head, 8, throwOnEndOfStream: false);
        if (n == 8 && CompoundFile.Magic.SequenceEqual(head))
        {
            // Auch alte Office-Dokumente sind Verbunddateien. Ohne die Tabelle mit den Eigenschaften ist es kein MSI.
            try
            {
                var msi = MsiFile.Read(file);
                if (msi.Properties.Count > 0) return Msi(msi, InstallerKinds.Msi, "Datenbank von Windows Installer");
            }
            catch (InvalidDataException ex) { logger?.LogInformation("MSI-Datei nicht lesbar: {Message}", ex.Message); }
            return null;
        }
        if (n < 2 || head[0] != 'M' || head[1] != 'Z') return null;
        PeFile pe;
        try { pe = new PeFile(file); }
        catch (InvalidDataException ex) { logger?.LogInformation("EXE-Datei nicht lesbar: {Message}", ex.Message); return null; }
        return Exe(file, pe, logger);
    }

    private static InstallerFacts Exe(Stream file, PeFile pe, ILogger? logger)
    {
        string? Get(string key) => Tidy(pe.Texts.GetValueOrDefault(key));
        var (kind, mark, inside) = Kind(file, pe);
        InstallerFacts? msi = null;
        if (kind == InstallerKinds.Wrapped)
            try { msi = MsiFile.Read(file, inside) is { Properties.Count: > 0 } content ? Msi(content, kind, mark!) : null; }
            catch (InvalidDataException ex) { logger?.LogDebug("Eingebettetes MSI nicht lesbar: {Message}", ex.Message); } // gepackt oder zerteilt
        var name = Program(Get("ProductName")) ?? msi?.Name ?? Program(Get("FileDescription"));
        // Ohne Namen sind die Angaben meist die der Vorlage, dann stimmt auch die Version nicht.
        if (name is null && kind == InstallerKinds.Squirrel) return new(kind, mark, Signer: Signer(pe.Signature), Arch: pe.Arch);
        return new(kind, mark, name,
            Version(Get("ProductVersion")) ?? msi?.Version ?? Version(Get("FileVersion")) ?? (pe.FileVersion is "0.0.0.0" ? null : Version(pe.FileVersion)),
            Get("CompanyName") ?? msi?.Publisher, Signer(pe.Signature), msi?.Arch ?? pe.Arch, msi?.ProductCode, msi?.UpgradeCode);
    }

    private static InstallerFacts Msi(MsiFile.Content msi, string kind, string mark)
    {
        string? Get(string key) => Tidy(msi.Properties.GetValueOrDefault(key));
        var arch = msi.Template?.Split(';')[0].ToLowerInvariant() switch { "x64" or "amd64" or "intel64" => "64", "arm64" => "arm64", null => null, _ => "32" };
        return new(kind, mark, Program(Get("ProductName")), Version(Get("ProductVersion")), Get("Manufacturer"), Signer(msi.Signature), arch, Code(Get("ProductCode")), Code(Get("UpgradeCode")));
    }

    // ---------- Art ----------

    private static (string Kind, string? Mark, long Inside) Kind(Stream file, PeFile pe)
    {
        if (pe.Sections.Contains(".wixburn")) return (InstallerKinds.Burn, "Abschnitt „.wixburn“", 0);
        if (pe.Manifest.Contains("JR.Inno.Setup", StringComparison.Ordinal)) return (InstallerKinds.Inno, "JR.Inno.Setup", 0);
        if (pe.Manifest.Contains("Nullsoft.NSIS", StringComparison.Ordinal)) return (InstallerKinds.Nsis, "Nullsoft.NSIS.exehead", 0);
        if (pe.Texts.Any(t => t.Value.Contains("built with Inno Setup", StringComparison.OrdinalIgnoreCase))) return (InstallerKinds.Inno, "This installation was built with Inno Setup", 0);
        if (pe.Manifest.Contains("InstallShield", StringComparison.OrdinalIgnoreCase) || pe.Texts.Any(t => t.Key.StartsWith("ISInternal", StringComparison.OrdinalIgnoreCase) || t.Value.Contains("InstallShield", StringComparison.OrdinalIgnoreCase)))
            return (InstallerKinds.InstallShield, "InstallShield", 0);
        if (pe.Texts.Any(t => t.Value.Contains("Squirrel", StringComparison.OrdinalIgnoreCase))) return (InstallerKinds.Squirrel, "Squirrel", 0);

        // Jetzt der Inhalt. Die Merkmale von NSIS und Squirrel stehen vorn, die von Inno Setup und ein MSI können überall stehen.
        var found = Scan(file, [Inno, Nsis, Squirrel, [.. CompoundFile.Magic]]);
        if (found[0] >= 0) return (InstallerKinds.Inno, "Inno Setup Setup Data", 0);
        if (found[1] >= 0 && found[1] <= pe.Overlay + 1024 * 1024) return (InstallerKinds.Nsis, "NullsoftInst", 0);
        if (found[2] >= 0 && found[2] <= pe.Overlay) return (InstallerKinds.Squirrel, "SquirrelTemp", 0);
        return found[3] >= 0 ? (InstallerKinds.Wrapped, "MSI-Paket in der EXE", found[3]) : (InstallerKinds.Unknown, null, 0);
    }

    private static readonly byte[] Inno = [.. "Inno Setup Setup Data"u8], Nsis = [0xEF, 0xBE, 0xAD, 0xDE, .. "NullsoftInst"u8], Squirrel = Encoding.Unicode.GetBytes("SquirrelTemp");

    /// <summary>Sucht mehrere Bytefolgen in einem Durchgang, -1 = nicht gefunden.</summary>
    internal static long[] Scan(Stream file, byte[][] needles)
    {
        var result = new long[needles.Length];
        Array.Fill(result, -1);
        var overlap = needles.Max(n => n.Length) - 1;
        var buffer = new byte[4 * 1024 * 1024];
        var (kept, start) = (0, 0L);
        file.Position = 0;
        while (result.Any(r => r < 0) && file.ReadAtLeast(buffer.AsSpan(kept), buffer.Length - kept, throwOnEndOfStream: false) is > 0 and var read)
        {
            var part = buffer.AsSpan(0, kept + read);
            for (var i = 0; i < needles.Length; i++) if (result[i] < 0 && part.IndexOf(needles[i]) is >= 0 and var at) result[i] = start + at;
            var keep = Math.Min(overlap, part.Length);
            start += part.Length - keep;
            part[^keep..].CopyTo(buffer);
            kept = keep;
        }
        return result;
    }

    // ---------- Texte ----------

    private static string? Tidy(string? text) => string.IsNullOrWhiteSpace(text) ? null : CleanText.Of(text.Trim()) is { Length: > 200 } wide ? wide[..200] : CleanText.Of(text.Trim());

    /// <summary>„Beispiel Setup“ und „Beispiel 2.57 (x64)“ heißen „Beispiel“. Bleibt nichts übrig, verrät die Datei keinen Namen.</summary>
    private static string? Program(string? name) => name is null ? null : Tail().Replace(Suffix().Replace(name, ""), "").Trim(' ', '-', '–', '_') is { Length: > 1 } rest && !Generic().IsMatch(rest) ? rest : null;
    [GeneratedRegex(@"[\s\-–_]+(setup|installer|installation|installationsprogramm|bootstrapper)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Suffix();
    [GeneratedRegex(@"\s+(version\s+)?v?\d+(\.\d+)+\b.*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Tail();
    [GeneratedRegex(@"^(setup|installer|installation|install|application|bootstrapper|squirrel-based application|self-extracting.*|setup launcher.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Generic();

    /// <summary>„5, 10, 3, 0“ und „v5.10.3 (x64)“ werden zu einer Version, die Bastion vergleichen kann.</summary>
    internal static string? Version(string? text)
    {
        if (text is null) return null;
        text = Commas().Replace(text, ".").Trim().TrimStart('v', 'V');
        return Leading().Match(text) is { Success: true, Value: var version } && PackageRules.ValidVersion(version) ? version : null;
    }
    [GeneratedRegex(@"\s*,\s*")] private static partial Regex Commas();
    [GeneratedRegex(@"^\d[A-Za-z0-9.+_-]{0,63}")] private static partial Regex Leading();
    private static string? Code(string? text) => Guid.TryParseExact(text, "B", out var id) ? id.ToString("B").ToUpperInvariant() : null;

    /// <summary>Name und Version aus „etikettendruck.5.10.3.x64.exe“, wenn die Datei selbst nichts verrät.</summary>
    public static (string? Name, string? Version) FromFileName(string fileName)
    {
        var bare = Path.GetFileNameWithoutExtension(fileName);
        var match = Numbered().Match(bare);
        var version = match.Success ? match.Groups[1].Value.Replace('_', '.') : null;
        var name = Noise().Replace(match.Success && match.Index > 0 ? bare[..match.Index] : match.Success ? bare[match.Length..] : bare, " ");
        name = Regex.Replace(name.Replace('_', ' '), @"\s+", " ").Trim(' ', '-', '.', '_');
        return (Tidy(name.Length > 0 ? name : bare), Version(version));
    }
    [GeneratedRegex(@"(?<![0-9])(?<![0-9]\.)[vV]?(\d+(?:[._]\d+){1,3})(?![0-9])")] private static partial Regex Numbered();
    [GeneratedRegex(@"(?<=^|[\s._-])(setup|installer|install|x64|x86|win64|win32|windows|win|amd64|arm64|64-?bit|32-?bit)(?=$|[\s._-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Noise();

    // ---------- Signatur ----------

    private static string? Signer(byte[]? signature)
    {
        if (signature is null) return null;
        try
        {
            var cms = new SignedCms();
            cms.Decode(signature);
            return cms.SignerInfos.Count > 0 ? Tidy(cms.SignerInfos[0].Certificate?.GetNameInfo(X509NameType.SimpleName, false)) : null;
        }
        catch (CryptographicException) { return null; }
    }
}
