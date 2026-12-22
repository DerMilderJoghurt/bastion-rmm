using Bastion.Server.Agents;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Updates;

/// <summary>Entscheidet, ob ein Agent eine neuere Version angeboten bekommt, und baut das signierte Angebot.</summary>
public sealed class AgentUpdateOffers(
    AgentPackageCatalog catalog,
    UpdateSigningKey signingKey,
    IOptions<BastionOptions> options)
{
    /// <summary>Version der Agent-Pakete auf diesem Server. Sie steigt nur, wenn sich am Agent etwas ändert.</summary>
    public static string PackageVersion => AppInfo.AgentVersion;

    public UpdateOfferDto? For(string? agentVersion, string? runtimeIdentifier)
    {
        if (!options.Value.AgentAutoUpdate || !signingKey.IsLoaded)
            return null;
        if (!UpdateSignature.IsValidVersion(agentVersion) || !UpdateSignature.IsValidVersion(PackageVersion))
            return null;
        if (UpdateSignature.CompareVersions(PackageVersion, agentVersion!) <= 0)
            return null;

        var platform = AgentPackageCatalog.FindPlatform(runtimeIdentifier);
        if (platform is null) return null;
        var package = catalog.Find(platform);
        if (package is null) return null;

        return new UpdateOfferDto(PackageVersion, platform.Rid, package.Sha256, package.SizeBytes,
            signingKey.Sign(platform.Rid, PackageVersion, package.Sha256));
    }
}
