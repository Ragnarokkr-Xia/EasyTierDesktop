using System.Numerics;
using System.Security.Cryptography;
using EasyTierDesktop.Contracts.Dto;

namespace EasyTierDesktop.Backend.Domain;

public static class X25519
{
    private const int KeySize = 32;

    private static readonly BigInteger Prime = BigInteger.Pow(2, 255) - 19;
    private static readonly BigInteger A24 = 121665;

    public static string GeneratePrivateKeyBase64()
    {
        return Convert.ToBase64String(RandomNumberGenerator.GetBytes(KeySize));
    }

    public static string DerivePublicKeyBase64(string privateKeyBase64)
    {
        byte[] privateKey;
        try
        {
            privateKey = Convert.FromBase64String(privateKeyBase64);
        }
        catch (FormatException)
        {
            throw new DomainException(ErrorCodes.ValidationFailed, "Invalid X25519 private key: not valid Base64.");
        }

        if (privateKey.Length != KeySize)
        {
            throw new DomainException(ErrorCodes.ValidationFailed, "Invalid X25519 private key: expected 32 bytes.");
        }

        return Convert.ToBase64String(DerivePublicKey(privateKey));
    }

    public static byte[] DerivePublicKey(ReadOnlySpan<byte> privateKey)
    {
        if (privateKey.Length != KeySize)
        {
            throw new ArgumentException("Private key must be 32 bytes.", nameof(privateKey));
        }

        var k = privateKey.ToArray();
        k[0] &= 248;
        k[31] &= 127;
        k[31] |= 64;

        Span<byte> basePoint = stackalloc byte[KeySize];
        basePoint[0] = 9;

        return ScalarMult(k, basePoint);
    }

    private static byte[] ScalarMult(byte[] scalar, ReadOnlySpan<byte> uCoordinate)
    {
        var uBytes = uCoordinate.ToArray();
        uBytes[31] &= 127;
        var x1 = FromLittleEndian(uBytes);
        var k = FromLittleEndian(scalar);

        var x2 = BigInteger.One;
        var z2 = BigInteger.Zero;
        var x3 = x1;
        var z3 = BigInteger.One;
        var swap = 0;

        for (var t = 254; t >= 0; t--)
        {
            var kt = (int)((k >> t) & BigInteger.One);
            swap ^= kt;
            if (swap != 0)
            {
                (x2, x3) = (x3, x2);
                (z2, z3) = (z3, z2);
            }

            swap = kt;

            var a = Mod(x2 + z2);
            var aa = Mod(a * a);
            var b = Mod(x2 - z2);
            var bb = Mod(b * b);
            var e = Mod(aa - bb);
            var c = Mod(x3 + z3);
            var d = Mod(x3 - z3);
            var da = Mod(d * a);
            var cb = Mod(c * b);

            x3 = Mod(Square(Mod(da + cb)));
            z3 = Mod(x1 * Square(Mod(da - cb)));
            x2 = Mod(aa * bb);
            z2 = Mod(e * Mod(aa + A24 * e));
        }

        if (swap != 0)
        {
            (x2, x3) = (x3, x2);
            (z2, z3) = (z3, z2);
        }

        var result = Mod(x2 * BigInteger.ModPow(z2, Prime - 2, Prime));
        return ToLittleEndian(result);
    }

    private static BigInteger Mod(BigInteger value)
    {
        var result = value % Prime;
        return result.Sign < 0 ? result + Prime : result;
    }

    private static BigInteger Square(BigInteger value) => Mod(value * value);

    private static BigInteger FromLittleEndian(byte[] bytes)
    {
        return new BigInteger(bytes, isUnsigned: true, isBigEndian: false);
    }

    private static byte[] ToLittleEndian(BigInteger value)
    {
        var raw = value.ToByteArray(isUnsigned: true, isBigEndian: false);
        var result = new byte[KeySize];
        Array.Copy(raw, result, Math.Min(raw.Length, KeySize));
        return result;
    }
}
