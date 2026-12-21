using Bastion.Agent.Updates;
using Bastion.Shared.Contracts;
using Bastion.Shared.Crypto;

namespace Bastion.Tests;

public class AgentToolTests
{
    private static (ToolOfferDto Offer, string PublicKey) SignedOffer()
    {
        var key = Ed25519.NewPrivateKey();
        var sha = new string('a', 64);
        var sig = Convert.ToBase64String(Ed25519.Sign(key, UpdateSignature.ToolPayload("ffmpeg", "win-x64", "8.1-abc", sha)));
        return (new ToolOfferDto("ffmpeg", "8.1-abc", "win-x64", sha, 1, sig), Convert.ToBase64String(Ed25519.PublicKeyOf(key)));
    }

    [Fact]
    public void ToolSignatureIsChecked()
    {
        var (offer, pub) = SignedOffer();
        Assert.True(AgentToolInstaller.Verify(offer, pub));
        Assert.False(AgentToolInstaller.Verify(offer with { Name = "pwsh" }, pub));
        Assert.False(AgentToolInstaller.Verify(offer with { Version = "9" }, pub));
        Assert.False(AgentToolInstaller.Verify(offer with { Sha256 = new string('b', 64) }, pub));
        Assert.False(AgentToolInstaller.Verify(offer, null));
    }

    [Fact]
    public void ToolSignatureIsNoUpdateSignature()
    {
        // Eine Tool-Signatur darf nie als Agent-Update durchgehen.
        var (offer, pub) = SignedOffer();
        var update = new UpdateOfferDto(offer.Version, offer.RuntimeIdentifier, offer.Sha256, 1, offer.Signature);
        Assert.False(AgentUpdater.VerifyOffer(update, pub));
    }

    [Fact]
    public void OnlyKnownToolsInNewVersions()
    {
        var (offer, _) = SignedOffer();
        Assert.True(AgentToolInstaller.Wanted(offer, null));
        Assert.True(AgentToolInstaller.Wanted(offer, "8.0-old"));
        Assert.False(AgentToolInstaller.Wanted(offer, "8.1-abc"));
        Assert.False(AgentToolInstaller.Wanted(offer with { Name = "../evil" }, null));
        Assert.Equal("8.1-abc__x", AgentToolPaths.DirectoryName("8.1-abc/\\x"));
    }

    [Fact]
    public void ServerCatalogOnlyServesKnownNames()
    {
        var dir = Bastion.Server.Updates.AgentToolCatalog.Directory;
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "pwsh-win-x64.zip"), [1, 2, 3]);
        File.WriteAllText(Path.Combine(dir, "pwsh-win-x64.version"), "7.6.11\n");
        try
        {
            var catalog = new Bastion.Server.Updates.AgentToolCatalog(null!, null!);
            var tool = catalog.Find("PWSH", "win-x64");
            Assert.NotNull(tool);
            Assert.Equal("7.6.11", tool.Version);
            Assert.Equal(3, tool.SizeBytes);
            Assert.Null(catalog.Find("../pwsh", "win-x64"));
            Assert.Null(catalog.Find("pwsh", "linux-x64"));
            Assert.Null(catalog.Find("ffmpeg", "win-x64"));
        }
        finally { Directory.Delete(dir, true); }
    }
}
