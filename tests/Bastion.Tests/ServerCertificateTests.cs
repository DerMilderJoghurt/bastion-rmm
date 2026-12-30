using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Bastion.Agent;
using Bastion.Agent.Services;
using Bastion.Server.Tls;
using Bastion.Shared.Contracts;
using Bastion.Shared.Crypto;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using static Bastion.Server.Tls.ServerCertificates;

namespace Bastion.Tests;

/// <summary>Eigenes Zertifikat und Let's Encrypt für den Webserver.</summary>
public class ServerCertificateTests
{
    private static X509Certificate2 Certificate(RSA key, string name = "rmm.example.de", bool authority = false, int days = 90)
    {
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        if (authority) request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        else { var names = new SubjectAlternativeNameBuilder(); names.AddDnsName(name); request.CertificateExtensions.Add(names.Build()); }
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-100), DateTimeOffset.UtcNow.AddDays(days));
    }

    private static byte[] Bytes(string text) => Encoding.ASCII.GetBytes(text);

    // ---- Datei lesen ----

    [Fact]
    public void Reads_pfx_and_pem_with_the_key_in_both_files()
    {
        using var key = RSA.Create(2048);
        using var certificate = Certificate(key);
        var (pem, secret) = (Bytes(certificate.ExportCertificatePem()), Bytes(key.ExportPkcs8PrivateKeyPem()));
        var sealedKey = Bytes(key.ExportEncryptedPkcs8PrivateKeyPem("geheim", new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1000)));
        foreach (var result in new[]
        {
            CertificateReader.Read(certificate.Export(X509ContentType.Pfx, "geheim"), null, "geheim"), CertificateReader.Read(pem, secret, null), CertificateReader.Read([.. pem, .. secret], null, null),
            CertificateReader.Read(certificate.RawData, secret, ""), CertificateReader.Read(pem, sealedKey, "geheim"),
        })
        {
            Assert.Null(result.Error);
            var (leaf, chain) = CertificateReader.Unpack(result.Pfx!);
            Assert.True(leaf.HasPrivateKey);
            Assert.Equal(certificate.Thumbprint, leaf.Thumbprint);
            Assert.Equal(["rmm.example.de"], CertificateReader.NamesOf(leaf));
            Assert.All(chain, c => Assert.Equal(leaf.Thumbprint, c.Thumbprint));
        }
    }

    [Fact]
    public void Refuses_what_does_not_fit()
    {
        using var key = RSA.Create(2048);
        using var other = RSA.Create(2048);
        using var certificate = Certificate(key);
        var pem = Bytes(certificate.ExportCertificatePem());
        var errors = new[]
        {
            CertificateReader.Read(pem, null, null).Error, CertificateReader.Read(pem, Bytes(other.ExportPkcs8PrivateKeyPem()), null).Error, CertificateReader.Read(certificate.Export(X509ContentType.Pfx, "geheim"), null, "falsch").Error,
            CertificateReader.Read(Bytes(Certificate(key, authority: true).ExportCertificatePem()), Bytes(key.ExportPkcs8PrivateKeyPem()), null).Error, CertificateReader.Read(Bytes(Certificate(key, days: -1).ExportCertificatePem()), Bytes(key.ExportPkcs8PrivateKeyPem()), null).Error,
            CertificateReader.Read(Bytes("kein Zertifikat"), null, null).Error, CertificateReader.Read([], null, null).Error,
        };
        Assert.All(errors, e => Assert.False(string.IsNullOrEmpty(e)));
        Assert.True(errors.Distinct().Count() >= 6);
    }

    [Theory]
    [InlineData("rmm.example.de", true)]
    [InlineData("RMM.Example.DE", true)]
    [InlineData("a.wild.example.de", true)]
    [InlineData("a.b.wild.example.de", false)]
    [InlineData("wild.example.de", false)]
    [InlineData("example.de", false)]
    public void Covers_follows_the_rules_for_wildcards(string host, bool fits) => Assert.Equal(fits, CertificateReader.Covers(["rmm.example.de", "*.wild.example.de"], host));

    // ---- Verlängern ----

    [Fact]
    public void Renews_in_the_last_third_and_waits_after_a_failure()
    {
        var from = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var entry = new Entry("acme", "", "AA", "", ["rmm.example.de"], "", from, from.AddDays(90), false, false, from);
        var values = new Values(Active: entry, Plan: new Plan(["rmm.example.de"], "http", "", ""));
        Assert.False(ServerCertificates.Due(values, from.AddDays(59)));
        Assert.True(ServerCertificates.Due(values, from.AddDays(61)));
        Assert.False(ServerCertificates.Due(values with { Active = entry with { Source = "upload" } }, from.AddDays(80)));
        Assert.False(ServerCertificates.Due(values with { Plan = null }, from.AddDays(80)));
        var failed = values with { Failed = 1, Tried = from.AddDays(61) };
        Assert.False(ServerCertificates.Due(failed, from.AddDays(61).AddMinutes(10)));
        Assert.True(ServerCertificates.Due(failed, from.AddDays(62)));
    }

    // ---- Nachweis am Agent ----

    [Fact]
    public async Task Agent_takes_a_new_certificate_only_from_its_own_server()
    {
        using var key = RSA.Create(2048);
        using var raw = Certificate(key, "localhost");
        using var certificate = X509CertificateLoader.LoadPkcs12(raw.Export(X509ContentType.Pfx), null);
        var thumbprint = Convert.ToHexString(SHA256.HashData(certificate.RawData));
        var (secret, open) = Signer();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrelHttpsConfiguration().ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0, l => l.UseHttps(certificate)));
        await using var app = builder.Build();
        app.MapGet(AgentProtocol.CertificatePath, (string nonce) => Results.Text(secret(ServerCertificateProof.Payload(nonce, thumbprint))));
        await app.StartAsync();
        var url = app.Urls.First().Replace("127.0.0.1", "localhost", StringComparison.Ordinal);

        async Task<(bool Proven, bool Accepted, string? Kept)> TryAsync(string? trusted)
        {
            var folder = Directory.CreateTempSubdirectory("bastion-zertifikat").FullName;
            try
            {
                var options = Options.Create(new AgentOptions { DataDirectory = folder, ServerCertificateThumbprint = new string('A', 64) });
                var store = new AgentStateStore(options, NullLogger<AgentStateStore>.Instance);
                store.Save(new AgentState(Guid.NewGuid(), "geheim", url, trusted));
                var validator = new ServerCertificateValidator(options, store);
                Assert.False(validator.Validate(certificate, System.Net.Security.SslPolicyErrors.None));
                Assert.True(validator.Refused);
                var proven = await validator.ProveAsync(url, default);
                return (proven, validator.Validate(certificate, System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors), store.Load()!.ServerCertificate);
            }
            finally { Directory.Delete(folder, true); }
        }

        Assert.Equal((true, true, thumbprint), await TryAsync(open));
        Assert.Equal((false, false, null), await TryAsync(Signer().Open));
        Assert.Equal((false, false, null), await TryAsync(null));
    }

    private static (Func<byte[], string> Sign, string Open) Signer()
    {
        var key = Ed25519.NewPrivateKey();
        return (data => Convert.ToBase64String(Ed25519.Sign(key, data)), Convert.ToBase64String(Ed25519.PublicKeyOf(key)));
    }
}
