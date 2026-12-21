using System.Formats.Tar;
using System.IO.Compression;
using Bastion.Agent.Updates;
using Bastion.Shared.Contracts;
using Bastion.Shared.Crypto;

namespace Bastion.Tests;

public class UpdateTests
{
    [Theory]
    [InlineData("0.4.0", "0.3.0", 1)]
    [InlineData("0.3.0", "0.4.0", -1)]
    [InlineData("0.4.0", "0.4.0", 0)]
    [InlineData("0.10.0", "0.9.9", 1)]
    [InlineData("0.4.0", "0.4.0-ci.3", 1)]
    [InlineData("0.4.0+abc", "0.4.0", 0)]
    public void VersionsCompareSemantically(string a, string b, int expected)
        => Assert.Equal(expected, Math.Sign(UpdateSignature.CompareVersions(a, b)));

    [Theory]
    [InlineData("0.4.0", true)]
    [InlineData("0.4.0-ci.1", true)]
    [InlineData("1.2", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void VersionValidation(string? value, bool valid) => Assert.Equal(valid, UpdateSignature.IsValidVersion(value));

    private static (UpdateOfferDto Offer, string PublicKey) SignedOffer()
    {
        var key = Ed25519.NewPrivateKey();
        var sha = new string('a', 64);
        var sig = Convert.ToBase64String(Ed25519.Sign(key, UpdateSignature.Payload("win-x64", "0.5.0", sha)));
        return (new UpdateOfferDto("0.5.0", "win-x64", sha, 123, sig), Convert.ToBase64String(Ed25519.PublicKeyOf(key)));
    }

    [Fact]
    public void ValidSignatureIsAccepted()
    {
        var (offer, pub) = SignedOffer();
        Assert.True(AgentUpdater.VerifyOffer(offer, pub));
    }

    [Fact]
    public void TamperedOfferIsRejected()
    {
        var (offer, pub) = SignedOffer();
        Assert.False(AgentUpdater.VerifyOffer(offer with { Version = "0.6.0" }, pub));
        Assert.False(AgentUpdater.VerifyOffer(offer with { Sha256 = new string('b', 64) }, pub));
        Assert.False(AgentUpdater.VerifyOffer(offer with { RuntimeIdentifier = "linux-x64" }, pub));
        Assert.False(AgentUpdater.VerifyOffer(offer with { Signature = "kaputt" }, pub));
    }

    [Fact]
    public void ForeignKeyOrMissingKeyIsRejected()
    {
        var (offer, _) = SignedOffer();
        var other = Convert.ToBase64String(Ed25519.PublicKeyOf(Ed25519.NewPrivateKey()));
        Assert.False(AgentUpdater.VerifyOffer(offer, other));
        Assert.False(AgentUpdater.VerifyOffer(offer, null));
    }

    [Fact]
    public void ExecutableIsExtractedFromTarGz()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var package = Path.Combine(dir.FullName, "p.tar.gz");
            using (var gz = new GZipStream(File.Create(package), CompressionLevel.Fastest))
            using (var tar = new TarWriter(gz))
            {
                tar.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "./"));
                var e = new PaxTarEntry(TarEntryType.RegularFile, "./bastion-agent") { DataStream = new MemoryStream([1, 2, 3]) };
                tar.WriteEntry(e);
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "./install.sh") { DataStream = new MemoryStream([9]) });
            }
            var target = Path.Combine(dir.FullName, "out");
            AgentUpdater.ExtractExecutable(package, "bastion-agent", target);
            Assert.Equal([1, 2, 3], File.ReadAllBytes(target));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void ExecutableIsExtractedFromZip()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var package = Path.Combine(dir.FullName, "p.zip");
            using (var zip = ZipFile.Open(package, ZipArchiveMode.Create))
            {
                using (var s = zip.CreateEntry("bastion-agent.exe").Open()) s.Write([4, 5]);
                using (var s = zip.CreateEntry("install.ps1").Open()) s.Write([6]);
            }
            var target = Path.Combine(dir.FullName, "out.exe");
            AgentUpdater.ExtractExecutable(package, "bastion-agent.exe", target);
            Assert.Equal([4, 5], File.ReadAllBytes(target));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void MissingExecutableFails()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var package = Path.Combine(dir.FullName, "p.zip");
            using (var zip = ZipFile.Open(package, ZipArchiveMode.Create))
                using (var s = zip.CreateEntry("other.exe").Open()) s.Write([1]);
            Assert.Throws<InvalidDataException>(() => AgentUpdater.ExtractExecutable(package, "bastion-agent.exe", Path.Combine(dir.FullName, "x")));
        }
        finally { dir.Delete(true); }
    }
}
