using Bastion.Server.Auth;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Microsoft.AspNetCore.DataProtection;

namespace Bastion.Tests;

public sealed class SiteTokensTests
{
    private static readonly SiteTokens Tokens = new(new EphemeralDataProtectionProvider());

    [Fact]
    public void Assign_SetsHashAndEncryptedCopy()
    {
        var site = new SiteEntity();
        var token = Tokens.Assign(site);

        Assert.StartsWith(SiteTokens.Prefix, token);
        Assert.True(SecretHasher.Verify(token, site.EnrollmentTokenHash));
        Assert.DoesNotContain(token, site.EnrollmentTokenProtected);
        Assert.Equal(token, Tokens.Reveal(site));
    }

    [Fact]
    public void Assign_Again_ReplacesToken()
    {
        var site = new SiteEntity();
        var first = Tokens.Assign(site);
        var second = Tokens.Assign(site);

        Assert.NotEqual(first, second);
        Assert.False(SecretHasher.Verify(first, site.EnrollmentTokenHash));
    }

    [Fact]
    public void Reveal_WithForeignKey_ReturnsEmpty()
    {
        var site = new SiteEntity();
        Tokens.Assign(site);
        var other = new SiteTokens(new EphemeralDataProtectionProvider());

        Assert.Equal("", other.Reveal(site));
    }

    [Theory]
    [InlineData("  Kunde  ", 200, "Kunde")]
    [InlineData(null, 10, "")]
    [InlineData("abcdef", 3, "abc")]
    public void Clean_TrimsAndTruncates(string? input, int max, string expected)
        => Assert.Equal(expected, Validation.Clean(input, max));
}
