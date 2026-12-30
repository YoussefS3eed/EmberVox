using System.Security.Cryptography;
using EmberVox.Storage;
using Xunit;

namespace EmberVox.Tests;

public sealed class AesGcmCryptoTests
{
    [Fact]
    public void RoundTrip_EncryptDecrypt_Succeeds()
    {
        var key = AesGcmEnvelopeCipher.GenerateMasterKey();
        using var cipher = new AesGcmEnvelopeCipher(key);

        const string original = "بعتّلك الـ link بتاع Figma على Slack — BAUS PR ready!";
        var encrypted = cipher.EncryptString(original, "dictation_records", "row-1");
        var decrypted = cipher.DecryptString(encrypted, "dictation_records", "row-1");

        Assert.Equal(original, decrypted);
        Assert.Equal(AesGcmEnvelopeCipher.CurrentVersion, encrypted[0]);
    }

    [Fact]
    public void Encrypt_UsesFreshRandomNonceEveryTime()
    {
        var key = AesGcmEnvelopeCipher.GenerateMasterKey();
        using var cipher = new AesGcmEnvelopeCipher(key);

        var c1 = cipher.EncryptString("same text", "dictation_records", "row-1");
        var c2 = cipher.EncryptString("same text", "dictation_records", "row-1");

        Assert.False(c1.AsSpan(1, 12).SequenceEqual(c2.AsSpan(1, 12)));
        Assert.False(c1.SequenceEqual(c2));
    }

    [Fact]
    public void Decrypt_TamperedAadOrCiphertext_ThrowsAuthenticationTagMismatch()
    {
        var key = AesGcmEnvelopeCipher.GenerateMasterKey();
        using var cipher = new AesGcmEnvelopeCipher(key);

        var encrypted = cipher.EncryptString("secret transcript", "dictation_records", "row-1");

        // Swapped row ID (AAD mismatch)
        Assert.Throws<AuthenticationTagMismatchException>(() =>
            cipher.DecryptString(encrypted, "dictation_records", "row-2"));

        // Flipped bit in ciphertext
        var tampered = encrypted.ToArray();
        tampered[^1] ^= 0x01;
        Assert.Throws<AuthenticationTagMismatchException>(() =>
            cipher.DecryptString(tampered, "dictation_records", "row-1"));
    }
}
