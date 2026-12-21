using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Bastion.Agent;
using Bastion.Agent.Services;
using Microsoft.Extensions.Options;

namespace Bastion.Tests;

public class ServerCertificateValidatorTests
{
    private static X509Certificate2 CreateCert()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return new CertificateRequest("CN=test", key, HashAlgorithmName.SHA256)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    private static ServerCertificateValidator Validator(string thumbprint)
        => new(Options.Create(new AgentOptions { ServerCertificateThumbprint = thumbprint }));

    [Fact]
    public void WithoutPin_RequiresValidChain()
    {
        using var cert = CreateCert();
        Assert.True(Validator("").Validate(cert, SslPolicyErrors.None));
        Assert.False(Validator("").Validate(cert, SslPolicyErrors.RemoteCertificateChainErrors));
    }

    [Fact]
    public void WithPin_AcceptsMatchingSelfSignedCert_InAnyFormat()
    {
        using var cert = CreateCert();
        var hex = cert.GetCertHashString(HashAlgorithmName.SHA256);
        var withColons = string.Join(':', hex.Chunk(2).Select(c => new string(c))).ToLowerInvariant();

        Assert.True(Validator(hex).Validate(cert, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.True(Validator(withColons).Validate(cert, SslPolicyErrors.RemoteCertificateChainErrors));
    }

    [Fact]
    public void WithPin_RejectsOtherCert()
    {
        using var pinned = CreateCert();
        using var other = CreateCert();
        var validator = Validator(pinned.GetCertHashString(HashAlgorithmName.SHA256));
        Assert.False(validator.Validate(other, SslPolicyErrors.None));
    }
}
