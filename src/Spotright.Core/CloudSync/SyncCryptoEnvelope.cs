using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Spotright.Core.CloudSync;

/// <summary>Parsed metadata header of a versioned <see cref="SyncCryptoEnvelope"/> binary payload.</summary>
public sealed record SyncEnvelopeHeader(
    byte FormatVersion,
    int Pbkdf2Iterations,
    int SaltLength,
    int NonceLength,
    int TagLength,
    int CiphertextLength);

/// <summary>
/// Pure zero-dependency AES-256-GCM end-to-end encryption envelope for Cloud Sync payloads.
/// Derives a unique 256-bit key per envelope with PBKDF2-HMAC-SHA256 (default 200,000 iterations),
/// binds the envelope header and caller-supplied associated data (<c>Key|Category</c>) into the GCM
/// authentication tag, and rejects wrong passphrases, tampered headers/ciphertext, or swapped AAD.
/// </summary>
public static class SyncCryptoEnvelope
{
    public const byte CurrentVersion = 1;
    public const int DefaultPbkdf2Iterations = 200_000;
    public const int MinPbkdf2Iterations = 10_000;
    public const int MaxPbkdf2Iterations = 5_000_000;

    public const int SaltSizeBytes = 16;
    public const int NonceSizeBytes = 12;
    public const int TagSizeBytes = 16;
    public const int KeySizeBytes = 32;

    // Layout: Magic(4) | Version(1) | KdfId(1) | CipherId(1) | Flags(1) | Iterations(4) | Salt(16) | Nonce(12) | Tag(16) | Ciphertext(N)
    private const int MagicOffset = 0;
    private const int VersionOffset = 4;
    private const int KdfIdOffset = 5;
    private const int CipherIdOffset = 6;
    private const int FlagsOffset = 7;
    private const int IterationsOffset = 8;
    private const int SaltOffset = 12;
    private const int NonceOffset = SaltOffset + SaltSizeBytes; // 28
    private const int AuthenticatedHeaderLength = NonceOffset + NonceSizeBytes; // 40
    private const int TagOffset = AuthenticatedHeaderLength; // 40
    private const int CiphertextOffset = TagOffset + TagSizeBytes; // 56

    /// <summary>Total fixed byte overhead (header + salt + nonce + GCM tag) before ciphertext.</summary>
    public const int HeaderOverheadBytes = CiphertextOffset;

    private const byte KdfPbkdf2Sha256 = 1;
    private const byte CipherAes256Gcm = 1;
    private static ReadOnlySpan<byte> MagicBytes => "SRSE"u8;

    /// <summary>Formats canonical AAD (<c>Key|Category</c>) for AEAD encryption and decryption.</summary>
    public static string BuildAssociatedData(string key, SyncCategory category) =>
        SyncRecord.BuildAssociatedData(key, category);

    /// <summary>
    /// Encrypts <paramref name="plaintext"/> using AES-256-GCM with a freshly generated 16-byte salt
    /// and 12-byte nonce, authenticating both the envelope header and <paramref name="associatedData"/>.
    /// </summary>
    public static byte[] Encrypt(
        ReadOnlySpan<byte> plaintext,
        string passphrase,
        string associatedData,
        int pbkdf2Iterations = DefaultPbkdf2Iterations)
    {
        ValidatePassphraseAndAad(passphrase, associatedData);
        ValidateIterations(pbkdf2Iterations);

        var output = new byte[checked(CiphertextOffset + plaintext.Length)];
        var outputSpan = output.AsSpan();

        MagicBytes.CopyTo(outputSpan[MagicOffset..]);
        outputSpan[VersionOffset] = CurrentVersion;
        outputSpan[KdfIdOffset] = KdfPbkdf2Sha256;
        outputSpan[CipherIdOffset] = CipherAes256Gcm;
        outputSpan[FlagsOffset] = 0;
        BinaryPrimitives.WriteInt32BigEndian(outputSpan[IterationsOffset..SaltOffset], pbkdf2Iterations);

        var salt = outputSpan.Slice(SaltOffset, SaltSizeBytes);
        var nonce = outputSpan.Slice(NonceOffset, NonceSizeBytes);
        var tag = outputSpan.Slice(TagOffset, TagSizeBytes);
        var ciphertext = outputSpan[CiphertextOffset..];

        RandomNumberGenerator.Fill(salt);
        RandomNumberGenerator.Fill(nonce);

        var effectiveAad = BuildEffectiveAad(outputSpan[..AuthenticatedHeaderLength], associatedData);
        var passphraseBytes = Encoding.UTF8.GetBytes(passphrase);
        var key = new byte[KeySizeBytes];
        try
        {
            Rfc2898DeriveBytes.Pbkdf2(
                passphraseBytes,
                salt,
                key,
                pbkdf2Iterations,
                HashAlgorithmName.SHA256);

            using var aes = new AesGcm(key, TagSizeBytes);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, effectiveAad);
            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(passphraseBytes);
        }
    }

    /// <summary>
    /// Decrypts and authenticates an envelope produced by <see cref="Encrypt"/>.
    /// Throws <see cref="CryptographicException"/> if the envelope is malformed, corrupted, tampered,
    /// decrypted with the wrong passphrase, or verified against mismatched <paramref name="associatedData"/>.
    /// </summary>
    public static byte[] Decrypt(byte[] envelope, string passphrase, string associatedData)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return Decrypt(envelope.AsSpan(), passphrase, associatedData);
    }

    /// <summary>
    /// Decrypts and authenticates an envelope span produced by <see cref="Encrypt"/>.
    /// </summary>
    public static byte[] Decrypt(ReadOnlySpan<byte> envelope, string passphrase, string associatedData)
    {
        ValidatePassphraseAndAad(passphrase, associatedData);
        var header = InspectHeader(envelope);

        var salt = envelope.Slice(SaltOffset, SaltSizeBytes);
        var nonce = envelope.Slice(NonceOffset, NonceSizeBytes);
        var tag = envelope.Slice(TagOffset, TagSizeBytes);
        var ciphertext = envelope[CiphertextOffset..];

        var effectiveAad = BuildEffectiveAad(envelope[..AuthenticatedHeaderLength], associatedData);
        var passphraseBytes = Encoding.UTF8.GetBytes(passphrase);
        var key = new byte[KeySizeBytes];
        var plaintext = new byte[header.CiphertextLength];
        try
        {
            Rfc2898DeriveBytes.Pbkdf2(
                passphraseBytes,
                salt,
                key,
                header.Pbkdf2Iterations,
                HashAlgorithmName.SHA256);

            using var aes = new AesGcm(key, TagSizeBytes);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, effectiveAad);
            return plaintext;
        }
        catch (CryptographicException)
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(passphraseBytes);
        }
    }

    /// <summary>Validates and parses the unencrypted envelope header without performing decryption.</summary>
    public static SyncEnvelopeHeader InspectHeader(ReadOnlySpan<byte> envelope)
    {
        if (envelope.Length < HeaderOverheadBytes)
        {
            throw new CryptographicException(
                $"Sync envelope is truncated ({envelope.Length} bytes; minimum is {HeaderOverheadBytes} bytes).");
        }

        if (!envelope[..MagicBytes.Length].SequenceEqual(MagicBytes))
        {
            throw new CryptographicException("Invalid sync envelope magic header.");
        }

        var version = envelope[VersionOffset];
        if (version != CurrentVersion)
        {
            throw new CryptographicException($"Unsupported sync envelope version {version}.");
        }

        var kdfId = envelope[KdfIdOffset];
        if (kdfId != KdfPbkdf2Sha256)
        {
            throw new CryptographicException($"Unsupported sync envelope KDF identifier {kdfId}.");
        }

        var cipherId = envelope[CipherIdOffset];
        if (cipherId != CipherAes256Gcm)
        {
            throw new CryptographicException($"Unsupported sync envelope cipher identifier {cipherId}.");
        }

        var flags = envelope[FlagsOffset];
        if (flags != 0)
        {
            throw new CryptographicException($"Unsupported sync envelope flags 0x{flags:X2}.");
        }

        var iterations = BinaryPrimitives.ReadInt32BigEndian(envelope[IterationsOffset..SaltOffset]);
        if (iterations < MinPbkdf2Iterations || iterations > MaxPbkdf2Iterations)
        {
            throw new CryptographicException(
                $"Sync envelope PBKDF2 iteration count {iterations} is outside allowed bounds [{MinPbkdf2Iterations}, {MaxPbkdf2Iterations}].");
        }

        return new SyncEnvelopeHeader(
            FormatVersion: version,
            Pbkdf2Iterations: iterations,
            SaltLength: SaltSizeBytes,
            NonceLength: NonceSizeBytes,
            TagLength: TagSizeBytes,
            CiphertextLength: envelope.Length - HeaderOverheadBytes);
    }

    private static byte[] BuildEffectiveAad(ReadOnlySpan<byte> headerBytes, string associatedData)
    {
        var aadTextBytes = Encoding.UTF8.GetBytes(associatedData);
        var combined = new byte[headerBytes.Length + aadTextBytes.Length];
        headerBytes.CopyTo(combined);
        aadTextBytes.CopyTo(combined.AsSpan(headerBytes.Length));
        return combined;
    }

    private static void ValidatePassphraseAndAad(string passphrase, string associatedData)
    {
        if (string.IsNullOrWhiteSpace(passphrase))
        {
            throw new ArgumentException("Sync encryption passphrase cannot be empty or whitespace.", nameof(passphrase));
        }

        if (string.IsNullOrWhiteSpace(associatedData))
        {
            throw new ArgumentException("Sync envelope associated data (Key|Category) cannot be empty.", nameof(associatedData));
        }
    }

    private static void ValidateIterations(int iterations)
    {
        if (iterations < MinPbkdf2Iterations || iterations > MaxPbkdf2Iterations)
        {
            throw new ArgumentOutOfRangeException(
                nameof(iterations),
                iterations,
                $"PBKDF2 iterations must be between {MinPbkdf2Iterations} and {MaxPbkdf2Iterations}.");
        }
    }
}
