using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Bastion.Server.OwnPackages;

namespace Bastion.Tests;

/// <summary>Erkennen von Installationsprogrammen an der Datei (ab 0.101.0).</summary>
public class InstallerReaderTests
{
    /// <summary>Kleines echtes MSI: „Büro Beispiel“ 8.2.0 von „Muster GmbH“, gepackt.</summary>
    private const string Msi = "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";

    private static byte[] MsiFile()
    {
        using var packed = new GZipStream(new MemoryStream(Convert.FromBase64String(Msi)), CompressionMode.Decompress);
        using MemoryStream all = new();
        packed.CopyTo(all);
        return all.ToArray();
    }

    /// <summary>Kleinste EXE, die sich lesen lässt: ein Abschnitt, dahinter die angehängten Daten.</summary>
    private static byte[] Exe(string section = ".text", byte[]? overlay = null, ushort machine = 0x8664)
    {
        var file = new byte[1024];
        "MZ"u8.CopyTo(file);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(60), 128);
        "PE\0\0"u8.CopyTo(file.AsSpan(128));
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(132), machine);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(134), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(148), 240);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(152), 0x20B);
        var table = file.AsSpan(152 + 240);
        Encoding.ASCII.GetBytes(section).CopyTo(table);
        BinaryPrimitives.WriteUInt32LittleEndian(table[16..], 512);
        BinaryPrimitives.WriteUInt32LittleEndian(table[20..], 512);
        return [.. file, .. overlay ?? []];
    }
    private static InstallerFacts? Read(byte[] file) => InstallerReader.Read(new MemoryStream(file));

    [Fact]
    public void Ein_MSI_nennt_Name_Version_Hersteller_und_Kennungen()
    {
        var facts = Read(MsiFile())!;
        Assert.Equal((InstallerKinds.Msi, "Büro Beispiel", "8.2.0", "Muster GmbH"), (facts.Kind, facts.Name, facts.Version, facts.Publisher));
        Assert.Equal(("{11111111-2222-3333-4444-555555555555}", "{99999999-2222-3333-4444-555555555555}"), (facts.ProductCode, facts.UpgradeCode));
        Assert.Null(facts.Signer);
    }

    [Fact]
    public void Die_Art_einer_EXE_steht_in_der_Datei()
    {
        Assert.Equal((InstallerKinds.Burn, "64"), (Read(Exe(".wixburn"))!.Kind, Read(Exe(".wixburn"))!.Arch));
        Assert.Equal((InstallerKinds.Inno, "Inno Setup Setup Data"), (Read(Exe(overlay: [.. new byte[5000], .. "Inno Setup Setup Data (6.3.0)"u8]))!.Kind, Read(Exe(overlay: [.. "Inno Setup Setup Data"u8]))!.Mark));
        Assert.Equal(InstallerKinds.Nsis, Read(Exe(overlay: [0, 0, 0, 0, 0xEF, 0xBE, 0xAD, 0xDE, .. "NullsoftInst"u8, .. new byte[40]]))!.Kind);
        Assert.Equal((InstallerKinds.Unknown, "32"), (Read(Exe(machine: 0x14C))!.Kind, Read(Exe(machine: 0x14C))!.Arch));
    }

    [Fact]
    public void Ein_MSI_in_der_EXE_verraet_auch_Name_und_Version()
    {
        var facts = Read(Exe(overlay: [.. new byte[777], .. MsiFile()]))!;
        Assert.Equal((InstallerKinds.Wrapped, "Büro Beispiel", "8.2.0"), (facts.Kind, facts.Name, facts.Version));
    }

    [Fact]
    public void Was_kein_Installationsprogramm_ist_oder_kaputt_ankam_faellt_durch()
    {
        Assert.Null(Read([]));
        Assert.Null(Read("Nur ein Text"u8.ToArray()));
        Assert.Null(Read("MZ und dann nichts"u8.ToArray()));
        var msi = MsiFile();
        // Abgeschnitten oder verdreht: Es darf nichts abstürzen und nichts ewig laufen.
        foreach (var length in new[] { 9, 512, 600, 2000, msi.Length / 2 }) Read(msi[..length]);
        var random = new Random(4);
        for (var i = 0; i < 300; i++)
        {
            var broken = msi.ToArray();
            for (var n = 0; n < 20; n++) broken[random.Next(8, broken.Length)] = (byte)random.Next(256);
            Read(broken);
        }
    }

    [Fact]
    public void Merkmale_ueber_die_Grenze_eines_Stuecks_hinweg()
    {
        var file = new byte[9_000_000];
        "Inno Setup Setup Data"u8.CopyTo(file.AsSpan(4 * 1024 * 1024 - 7));
        Assert.Equal([4L * 1024 * 1024 - 7, -1], InstallerReader.Scan(new MemoryStream(file), [[.. "Inno Setup Setup Data"u8], [.. "fehlt"u8]]));
    }

    [Theory]
    [InlineData("etikettendruck.5.10.3.x64.exe", "etikettendruck", "5.10.3")]
    [InlineData("warenwirtschaft-setup.exe", "warenwirtschaft", null)]
    [InlineData("Beispiel_Setup_v2.1.exe", "Beispiel", "2.1")]
    [InlineData("tool-1_2_3-win64.exe", "tool", "1.2.3")]
    [InlineData("app7zip-x64.msi", "app7zip", null)]
    [InlineData("setup.exe", "setup", null)]
    public void Name_und_Version_aus_dem_Dateinamen(string file, string name, string? version) => Assert.Equal((name, version), InstallerReader.FromFileName(file));

    [Theory]
    [InlineData("5, 10, 3, 0", "5.10.3.0")]
    [InlineData("v5.10.3 (x64)", "5.10.3")]
    [InlineData("Version", null)]
    [InlineData("", null)]
    public void Schreibweisen_der_Version(string text, string? version) => Assert.Equal(version, InstallerReader.Version(text));
}
