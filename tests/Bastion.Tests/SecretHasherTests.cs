using Bastion.Server.Auth;

namespace Bastion.Tests;

public class SecretHasherTests
{
    [Fact]
    public void NewSecret_IsUrlSafeAndUnique()
    {
        var a = SecretHasher.NewSecret();
        var b = SecretHasher.NewSecret();

        Assert.NotEqual(a, b);
        Assert.Equal(43, a.Length); // 32 Byte Base64 ohne Padding
        Assert.DoesNotContain('+', a);
        Assert.DoesNotContain('/', a);
    }

    [Fact]
    public void Verify_AcceptsOnlyMatchingSecret()
    {
        var secret = SecretHasher.NewSecret();
        var hash = SecretHasher.Hash(secret);

        Assert.True(SecretHasher.Verify(secret, hash));
        Assert.False(SecretHasher.Verify(secret + "x", hash));
    }

    [Theory]
    [InlineData("token", "token", true)]
    [InlineData("token", "Token", false)]
    [InlineData("", "token", false)]
    public void FixedTimeEquals_ComparesExactly(string a, string b, bool expected)
        => Assert.Equal(expected, SecretHasher.FixedTimeEquals(a, b));
}
