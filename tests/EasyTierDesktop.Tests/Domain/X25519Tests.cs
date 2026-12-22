using EasyTierDesktop.Backend.Domain;
using Xunit;

namespace EasyTierDesktop.Tests.Domain;

public class X25519Tests
{
    private const string AlicePrivateHex =
        "77076d0a7318a57d3c16c17251b26645df4c2f87ebc0992ab177fba51db92c2a";

    private const string AlicePublicHex =
        "8520f0098930a754748b7ddcb43ef75a0dbf3a0d26381af4eba4a98eaa9b4e6a";

    [Fact]
    public void X25519_Matches_Rfc7748_Alice_Vector()
    {
        var privateKey = Convert.FromHexString(AlicePrivateHex);
        var publicKey = X25519.DerivePublicKey(privateKey);

        Assert.Equal(AlicePublicHex, Convert.ToHexString(publicKey).ToLowerInvariant());
    }

    [Fact]
    public void DerivePublicKeyBase64_Matches_Rfc7748_Alice_Vector()
    {
        var privateBase64 = Convert.ToBase64String(Convert.FromHexString(AlicePrivateHex));
        var publicBase64 = X25519.DerivePublicKeyBase64(privateBase64);

        Assert.Equal(AlicePublicHex, Convert.ToHexString(Convert.FromBase64String(publicBase64)).ToLowerInvariant());
    }

    [Fact]
    public void GeneratePrivateKeyBase64_Returns_32_Byte_Key_And_Derives_32_Byte_Public_Key()
    {
        var privateBase64 = X25519.GeneratePrivateKeyBase64();
        var privateBytes = Convert.FromBase64String(privateBase64);
        var publicBytes = Convert.FromBase64String(X25519.DerivePublicKeyBase64(privateBase64));

        Assert.Equal(32, privateBytes.Length);
        Assert.Equal(32, publicBytes.Length);
        Assert.Equal(44, privateBase64.Length);
        Assert.EndsWith("=", privateBase64);
    }

    [Fact]
    public void Generated_Keys_Are_Random()
    {
        var first = X25519.GeneratePrivateKeyBase64();
        var second = X25519.GeneratePrivateKeyBase64();

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void DerivePublicKeyBase64_Rejects_Invalid_Key_Length()
    {
        var bad = Convert.ToBase64String(new byte[16]);

        var ex = Assert.Throws<DomainException>(() => X25519.DerivePublicKeyBase64(bad));
        Assert.Equal("validation_failed", ex.Code);
    }
}
