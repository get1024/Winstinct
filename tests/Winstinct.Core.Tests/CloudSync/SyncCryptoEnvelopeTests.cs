using System.Security.Cryptography;
using System.Text;
using Winstinct.Core.CloudSync;

namespace Winstinct.Core.Tests.CloudSync;

public class SyncCryptoEnvelopeTests
{
    private const string Passphrase = "correct horse battery staple — Winstinct E2EE!";
    private const int FastTestIterations = 10_000;

    [Fact]
    public void EncryptDecryptRoundTripsWithDefault200kIterationsAndInspectableHeader()
    {
        var plaintext = Encoding.UTF8.GetBytes("""{"themeMode":"dark","hotkey":"Alt+Space","notes":"你好 Winstinct"}""");
        var aad = SyncCryptoEnvelope.BuildAssociatedData("settings.json", SyncCategory.Settings);

        var envelope = SyncCryptoEnvelope.Encrypt(plaintext, Passphrase, aad);
        var header = SyncCryptoEnvelope.InspectHeader(envelope);

        Assert.Equal(SyncCryptoEnvelope.CurrentVersion, header.FormatVersion);
        Assert.Equal(SyncCryptoEnvelope.DefaultPbkdf2Iterations, header.Pbkdf2Iterations);
        Assert.Equal(16, header.SaltLength);
        Assert.Equal(12, header.NonceLength);
        Assert.Equal(16, header.TagLength);
        Assert.Equal(plaintext.Length, header.CiphertextLength);
        Assert.Equal(SyncCryptoEnvelope.HeaderOverheadBytes + plaintext.Length, envelope.Length);

        var decrypted = SyncCryptoEnvelope.Decrypt(envelope, Passphrase, aad);
        Assert.Equal(plaintext, decrypted);
    }

    [Fact]
    public void EncryptUsesFreshRandomSaltAndNoncePerEnvelope()
    {
        var plaintext = Encoding.UTF8.GetBytes("identical payload");
        var aad = SyncCryptoEnvelope.BuildAssociatedData("snippets/hello.md", SyncCategory.Snippets);

        var env1 = SyncCryptoEnvelope.Encrypt(plaintext, Passphrase, aad, FastTestIterations);
        var env2 = SyncCryptoEnvelope.Encrypt(plaintext, Passphrase, aad, FastTestIterations);

        Assert.NotEqual(env1, env2);
        Assert.Equal(plaintext, SyncCryptoEnvelope.Decrypt(env1, Passphrase, aad));
        Assert.Equal(plaintext, SyncCryptoEnvelope.Decrypt(env2, Passphrase, aad));
    }

    [Fact]
    public void EncryptDecryptHandlesEmptyAndLargeBinaryPayloads()
    {
        var aadEmpty = SyncCryptoEnvelope.BuildAssociatedData("notes/empty.md", SyncCategory.Notes);
        var emptyEnv = SyncCryptoEnvelope.Encrypt(ReadOnlySpan<byte>.Empty, Passphrase, aadEmpty, FastTestIterations);
        Assert.Equal(SyncCryptoEnvelope.HeaderOverheadBytes, emptyEnv.Length);
        Assert.Empty(SyncCryptoEnvelope.Decrypt(emptyEnv, Passphrase, aadEmpty));

        var large = new byte[128 * 1024];
        RandomNumberGenerator.Fill(large);
        var aadLarge = SyncCryptoEnvelope.BuildAssociatedData("clipboard/img-01.png", SyncCategory.ClipboardImages);
        var largeEnv = SyncCryptoEnvelope.Encrypt(large, Passphrase, aadLarge, FastTestIterations);
        Assert.Equal(large, SyncCryptoEnvelope.Decrypt(largeEnv, Passphrase, aadLarge));
    }

    [Fact]
    public void DecryptRejectsWrongPassphrase()
    {
        var plaintext = Encoding.UTF8.GetBytes("top secret winstinct note");
        var aad = SyncCryptoEnvelope.BuildAssociatedData("notes/secret.md", SyncCategory.Notes);
        var envelope = SyncCryptoEnvelope.Encrypt(plaintext, Passphrase, aad, FastTestIterations);

        Assert.ThrowsAny<CryptographicException>(() =>
            SyncCryptoEnvelope.Decrypt(envelope, "wrong-passphrase", aad));
    }

    [Fact]
    public void DecryptRejectsSwappedAssociatedDataKeyOrCategory()
    {
        var plaintext = Encoding.UTF8.GetBytes("snippet body");
        var originalAad = SyncCryptoEnvelope.BuildAssociatedData("snippets/greet.md", SyncCategory.Snippets);
        var envelope = SyncCryptoEnvelope.Encrypt(plaintext, Passphrase, originalAad, FastTestIterations);

        var swappedKeyAad = SyncCryptoEnvelope.BuildAssociatedData("snippets/other.md", SyncCategory.Snippets);
        var swappedCategoryAad = SyncCryptoEnvelope.BuildAssociatedData("snippets/greet.md", SyncCategory.Notes);

        Assert.ThrowsAny<CryptographicException>(() =>
            SyncCryptoEnvelope.Decrypt(envelope, Passphrase, swappedKeyAad));
        Assert.ThrowsAny<CryptographicException>(() =>
            SyncCryptoEnvelope.Decrypt(envelope, Passphrase, swappedCategoryAad));
    }

    [Theory]
    [InlineData(0)]   // magic header
    [InlineData(4)]   // version byte
    [InlineData(7)]   // flags byte
    [InlineData(11)]  // PBKDF2 iteration byte
    [InlineData(12)]  // salt byte
    [InlineData(28)]  // nonce byte
    [InlineData(40)]  // GCM tag byte
    [InlineData(56)]  // first ciphertext byte
    [InlineData(65)]  // middle ciphertext byte
    public void DecryptRejectsAnyBitFlipAcrossHeaderSaltNonceTagOrCiphertext(int byteIndex)
    {
        var plaintext = Encoding.UTF8.GetBytes("Winstinct zero-knowledge E2EE payload!");
        var aad = SyncCryptoEnvelope.BuildAssociatedData("quicklinks.json", SyncCategory.Quicklinks);
        var envelope = SyncCryptoEnvelope.Encrypt(plaintext, Passphrase, aad, FastTestIterations);

        var tampered = envelope.ToArray();
        tampered[byteIndex] ^= 0x01;

        Assert.ThrowsAny<CryptographicException>(() =>
            SyncCryptoEnvelope.Decrypt(tampered, Passphrase, aad));
    }

    [Fact]
    public void RejectsTruncatedEnvelopesAndInvalidParameters()
    {
        var aad = SyncCryptoEnvelope.BuildAssociatedData("settings.json", SyncCategory.Settings);
        var sample = Encoding.UTF8.GetBytes("abc");

        Assert.Throws<ArgumentException>(() => SyncCryptoEnvelope.Encrypt(sample, "", aad, FastTestIterations));
        Assert.Throws<ArgumentException>(() => SyncCryptoEnvelope.Encrypt(sample, "   ", aad, FastTestIterations));
        Assert.Throws<ArgumentException>(() => SyncCryptoEnvelope.Encrypt(sample, Passphrase, "", FastTestIterations));
        Assert.Throws<ArgumentOutOfRangeException>(() => SyncCryptoEnvelope.Encrypt(sample, Passphrase, aad, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => SyncCryptoEnvelope.Encrypt(sample, Passphrase, aad, 10_000_000));

        Assert.Throws<CryptographicException>(() => SyncCryptoEnvelope.Decrypt(new byte[10], Passphrase, aad));
        Assert.Throws<CryptographicException>(() => SyncCryptoEnvelope.Decrypt(new byte[SyncCryptoEnvelope.HeaderOverheadBytes], Passphrase, aad));
    }
}
