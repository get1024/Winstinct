using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Winstinct.Core.Quicklinks;
using Winstinct.Core.Snippets;

namespace Winstinct.Core.Backup;

/// <summary>Key derivation algorithm supported for encrypted <c>.rayconfig</c> archives.</summary>
public enum RayconfigKdfKind
{
    Scrypt,
    Pbkdf2Sha256,
}

/// <summary>
/// Pure preview result extracted from a plain JSON or encrypted <c>.rayconfig</c> export.
/// Stores are never mutated until the caller explicitly confirms and commits these entries.
/// </summary>
public sealed record RaycastImportResult(
    IReadOnlyList<QuicklinkEntry> Quicklinks,
    IReadOnlyList<SnippetEntry> Snippets,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Pure C# RFC 7914 Scrypt key derivation function (zero external NuGet dependencies).
/// </summary>
public static class ScryptKdf
{
    public const int DefaultCostN = 16_384;
    public const int DefaultBlockSizeR = 8;
    public const int DefaultParallelP = 1;
    public const int MaxCostN = 1 << 20;
    public const int MaxBlockSizeR = 64;
    public const int MaxParallelP = 16;
    public const long MaxMemoryBytes = 128L * 1024 * 1024;
    public const int MaxDerivedKeyLength = 1024;

    /// <summary>Derives a key using RFC 7914 Scrypt with HMAC-SHA256 PBKDF2 and Salsa20/8 Core.</summary>
    public static byte[] DeriveKey(
        ReadOnlySpan<byte> password,
        ReadOnlySpan<byte> salt,
        int costN,
        int blockSizeR,
        int parallelP,
        int derivedKeyLength)
    {
        if (costN < 2 || costN > MaxCostN || (costN & (costN - 1)) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(costN), $"Scrypt N must be a power of 2 in [2, {MaxCostN}].");
        }
        if (blockSizeR < 1 || blockSizeR > MaxBlockSizeR)
        {
            throw new ArgumentOutOfRangeException(nameof(blockSizeR), $"Scrypt r must be in [1, {MaxBlockSizeR}].");
        }
        if (parallelP < 1 || parallelP > MaxParallelP)
        {
            throw new ArgumentOutOfRangeException(nameof(parallelP), $"Scrypt p must be in [1, {MaxParallelP}].");
        }
        if (derivedKeyLength < 1 || derivedKeyLength > MaxDerivedKeyLength)
        {
            throw new ArgumentOutOfRangeException(nameof(derivedKeyLength), $"Derived key length must be in [1, {MaxDerivedKeyLength}].");
        }

        var romixBytes = (long)costN * blockSizeR * 128L;
        if (romixBytes > MaxMemoryBytes)
        {
            throw new InvalidDataException(
                $"Scrypt memory requirement ({romixBytes} bytes) exceeds safety limit ({MaxMemoryBytes} bytes).");
        }

        var blockBytes = checked(128 * blockSizeR);
        var bLength = checked(parallelP * blockBytes);
        var b = Rfc2898DeriveBytes.Pbkdf2(password, salt, 1, HashAlgorithmName.SHA256, bLength);

        var wordsPerBlock = 32 * blockSizeR;
        var scratchX = new uint[wordsPerBlock];
        var scratchY = new uint[wordsPerBlock];
        var scratchV = new uint[checked(costN * wordsPerBlock)];

        try
        {
            for (var i = 0; i < parallelP; i++)
            {
                var blockSlice = b.AsSpan(i * blockBytes, blockBytes);
                ReadUInt32LittleEndian(blockSlice, scratchX);
                RoMix(scratchX, scratchY, scratchV, blockSizeR, costN);
                WriteUInt32LittleEndian(scratchX, blockSlice);
            }

            return Rfc2898DeriveBytes.Pbkdf2(password, b, 1, HashAlgorithmName.SHA256, derivedKeyLength);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(b);
            Array.Clear(scratchX);
            Array.Clear(scratchY);
            Array.Clear(scratchV);
        }
    }

    private static void RoMix(uint[] x, uint[] y, uint[] v, int r, int n)
    {
        var wordsPerBlock = 32 * r;
        var mask = (ulong)(n - 1);

        for (var i = 0; i < n; i++)
        {
            Array.Copy(x, 0, v, i * wordsPerBlock, wordsPerBlock);
            BlockMix(x, y, r);
            Array.Copy(y, 0, x, 0, wordsPerBlock);
        }

        for (var i = 0; i < n; i++)
        {
            var lastChunkOffset = (2 * r - 1) * 16;
            var jLong = ((ulong)x[lastChunkOffset] | ((ulong)x[lastChunkOffset + 1] << 32)) & mask;
            var vOffset = (int)jLong * wordsPerBlock;

            for (var k = 0; k < wordsPerBlock; k++)
            {
                x[k] ^= v[vOffset + k];
            }

            BlockMix(x, y, r);
            Array.Copy(y, 0, x, 0, wordsPerBlock);
        }
    }

    private static void BlockMix(uint[] input, uint[] output, int r)
    {
        Span<uint> x = stackalloc uint[16];
        var chunks = 2 * r;
        input.AsSpan((chunks - 1) * 16, 16).CopyTo(x);

        for (var i = 0; i < chunks; i++)
        {
            var chunkOffset = i * 16;
            for (var k = 0; k < 16; k++)
            {
                x[k] ^= input[chunkOffset + k];
            }

            Salsa20Core8(x);

            var destChunk = (i & 1) == 0 ? (i >> 1) : (r + (i >> 1));
            x.CopyTo(output.AsSpan(destChunk * 16, 16));
        }
    }

    private static void Salsa20Core8(Span<uint> block)
    {
        Span<uint> x = stackalloc uint[16];
        block.CopyTo(x);

        for (var round = 0; round < 4; round++)
        {
            // Column round
            x[4] ^= BitOperations.RotateLeft(x[0] + x[12], 7);
            x[8] ^= BitOperations.RotateLeft(x[4] + x[0], 9);
            x[12] ^= BitOperations.RotateLeft(x[8] + x[4], 13);
            x[0] ^= BitOperations.RotateLeft(x[12] + x[8], 18);

            x[9] ^= BitOperations.RotateLeft(x[5] + x[1], 7);
            x[13] ^= BitOperations.RotateLeft(x[9] + x[5], 9);
            x[1] ^= BitOperations.RotateLeft(x[13] + x[9], 13);
            x[5] ^= BitOperations.RotateLeft(x[1] + x[13], 18);

            x[14] ^= BitOperations.RotateLeft(x[10] + x[6], 7);
            x[2] ^= BitOperations.RotateLeft(x[14] + x[10], 9);
            x[6] ^= BitOperations.RotateLeft(x[2] + x[14], 13);
            x[10] ^= BitOperations.RotateLeft(x[6] + x[2], 18);

            x[3] ^= BitOperations.RotateLeft(x[15] + x[11], 7);
            x[7] ^= BitOperations.RotateLeft(x[3] + x[15], 9);
            x[11] ^= BitOperations.RotateLeft(x[7] + x[3], 13);
            x[15] ^= BitOperations.RotateLeft(x[11] + x[7], 18);

            // Row round
            x[1] ^= BitOperations.RotateLeft(x[0] + x[3], 7);
            x[2] ^= BitOperations.RotateLeft(x[1] + x[0], 9);
            x[3] ^= BitOperations.RotateLeft(x[2] + x[1], 13);
            x[0] ^= BitOperations.RotateLeft(x[3] + x[2], 18);

            x[6] ^= BitOperations.RotateLeft(x[5] + x[4], 7);
            x[7] ^= BitOperations.RotateLeft(x[6] + x[5], 9);
            x[4] ^= BitOperations.RotateLeft(x[7] + x[6], 13);
            x[5] ^= BitOperations.RotateLeft(x[4] + x[7], 18);

            x[11] ^= BitOperations.RotateLeft(x[10] + x[9], 7);
            x[8] ^= BitOperations.RotateLeft(x[11] + x[10], 9);
            x[9] ^= BitOperations.RotateLeft(x[8] + x[11], 13);
            x[10] ^= BitOperations.RotateLeft(x[9] + x[8], 18);

            x[12] ^= BitOperations.RotateLeft(x[15] + x[14], 7);
            x[13] ^= BitOperations.RotateLeft(x[12] + x[15], 9);
            x[14] ^= BitOperations.RotateLeft(x[13] + x[12], 13);
            x[15] ^= BitOperations.RotateLeft(x[14] + x[13], 18);
        }

        for (var i = 0; i < 16; i++)
        {
            block[i] += x[i];
        }
    }

    private static void ReadUInt32LittleEndian(ReadOnlySpan<byte> bytes, uint[] dest)
    {
        for (var i = 0; i < dest.Length; i++)
        {
            dest[i] = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(i * 4, 4));
        }
    }

    private static void WriteUInt32LittleEndian(uint[] source, Span<byte> dest)
    {
        for (var i = 0; i < source.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(i * 4, 4), source[i]);
        }
    }
}

/// <summary>
/// Pure importer for plain JSON exports and password-encrypted <c>.rayconfig</c> archives.
/// Extracts Winstinct <see cref="QuicklinkEntry"/> and <see cref="SnippetEntry"/> previews without mutating stores.
/// </summary>
public static partial class RaycastImporter
{
    private const int TagBytes = 16;
    private const int KeyBytes = 32;
    private const int DefaultPbkdf2Iterations = 600_000;
    private const int MaxPbkdf2Iterations = 2_000_000;
    private const int MaxHeaderCompressedBytes = 1 * 1024 * 1024;
    private const int MaxHeaderDecompressedBytes = 4 * 1024 * 1024;
    private const int MaxPayloadDecompressedBytes = 50 * 1024 * 1024;

    private static readonly byte[] Raycfg3Magic = "RAYCFG3\n"u8.ToArray();
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions WriteJsonOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static readonly JsonDocumentOptions ParseJsonOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Reads and parses a plain JSON or encrypted <c>.rayconfig</c> file from disk.</summary>
    public static RaycastImportResult ImportFromFile(string filePath, string? password = null, DateTimeOffset? now = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var bytes = File.ReadAllBytes(filePath);
        return ImportFromBytes(bytes, password, now);
    }

    /// <summary>Parses a plain JSON, gzipped JSON, or password-encrypted <c>.rayconfig</c> payload.</summary>
    public static RaycastImportResult ImportFromBytes(ReadOnlySpan<byte> data, string? password = null, DateTimeOffset? now = null)
    {
        if (data.IsEmpty)
        {
            throw new InvalidDataException("Import file is empty.");
        }

        // 1. RAYCFG3\n binary container (standard encrypted .rayconfig)
        if (data.Length >= Raycfg3Magic.Length && data[..Raycfg3Magic.Length].SequenceEqual(Raycfg3Magic))
        {
            var decryptedJson = DecryptRaycfg3(data, password);
            return ImportFromJson(decryptedJson, now);
        }

        // 2. Gzip-compressed plain JSON
        if (IsGzipHeader(data))
        {
            var decompressed = GunzipBounded(data, MaxPayloadDecompressedBytes);
            return ImportFromBytes(decompressed, password, now);
        }

        // 3. Plain UTF-8 JSON (or JSON-wrapped encrypted envelope)
        var trimmedStart = TrimBomAndWhitespace(data);
        if (!trimmedStart.IsEmpty && (trimmedStart[0] == (byte)'{' || trimmedStart[0] == (byte)'['))
        {
            var text = Encoding.UTF8.GetString(trimmedStart);
            if (TryDecryptJsonEnvelope(text, password, out var decryptedEnvelopeJson))
            {
                return ImportFromJson(decryptedEnvelopeJson, now);
            }
            return ImportFromJson(text, now);
        }

        // 4. Raw headerless encrypted blob: salt(16) || iv(16 or 12) || ciphertext || tag(16)
        if (!string.IsNullOrEmpty(password) && data.Length >= 16 + 12 + TagBytes)
        {
            var decrypted = DecryptRawEncryptedBlob(data, password);
            return ImportFromBytes(decrypted, password: null, now);
        }

        throw new InvalidDataException("Unrecognized import format. Provide a valid JSON export or encrypted .rayconfig file.");
    }

    /// <summary>Extracts Quicklinks and Snippets from a plain JSON export without mutating any Winstinct stores.</summary>
    public static RaycastImportResult ImportFromJson(string json, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (string.IsNullOrWhiteSpace(json))
        {
            return new RaycastImportResult([], [], ["Import JSON was empty."]);
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, ParseJsonOptions);
        }
        catch (JsonException ex)
        {
            throw new FormatException($"Invalid import JSON: {ex.Message}", ex);
        }

        using (doc)
        {
            var timestamp = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
            var quicklinks = new List<QuicklinkEntry>();
            var snippets = new List<SnippetEntry>();
            var warnings = new List<string>();
            var seenQuicklinkKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenSnippetKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                ExtractMixedArray(root, timestamp, quicklinks, snippets, warnings, seenQuicklinkKeys, seenSnippetKeys);
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                ExtractFromObject(root, timestamp, quicklinks, snippets, warnings, seenQuicklinkKeys, seenSnippetKeys);
            }
            else
            {
                warnings.Add($"Unsupported top-level JSON value kind '{root.ValueKind}'.");
            }

            return new RaycastImportResult(quicklinks, snippets, warnings);
        }
    }

    /// <summary>
    /// Creates an encrypted <c>RAYCFG3</c> <c>.rayconfig</c> archive using AES-256-GCM and Scrypt or PBKDF2-SHA256.
    /// Useful for interoperable archive generation and deterministic round-trip testing.
    /// </summary>
    public static byte[] CreateEncryptedRayconfig(
        string payloadJson,
        string password,
        RayconfigKdfKind kdf = RayconfigKdfKind.Scrypt,
        int? scryptCostN = null,
        int? pbkdf2Iterations = null,
        int ivLength = 16,
        ReadOnlySpan<byte> saltOverride = default,
        ReadOnlySpan<byte> ivOverride = default)
    {
        ArgumentNullException.ThrowIfNull(payloadJson);
        if (string.IsNullOrEmpty(password))
        {
            throw new ArgumentException("Password is required to encrypt a .rayconfig archive.", nameof(password));
        }
        if (ivLength is not (12 or 16))
        {
            throw new ArgumentOutOfRangeException(nameof(ivLength), "IV length must be 12 or 16 bytes.");
        }

        var salt = saltOverride.IsEmpty ? RandomNumberGenerator.GetBytes(16) : saltOverride.ToArray();
        var iv = ivOverride.IsEmpty ? RandomNumberGenerator.GetBytes(ivLength) : ivOverride.ToArray();
        if (iv.Length != ivLength)
        {
            throw new ArgumentException($"IV override length ({iv.Length}) must match ivLength ({ivLength}).", nameof(ivOverride));
        }

        var costN = scryptCostN ?? ScryptKdf.DefaultCostN;
        var iterations = pbkdf2Iterations ?? DefaultPbkdf2Iterations;

        var passwordBytes = Utf8NoBom.GetBytes(password);
        byte[] key;
        try
        {
            key = kdf switch
            {
                RayconfigKdfKind.Scrypt => ScryptKdf.DeriveKey(
                    passwordBytes, salt, costN, ScryptKdf.DefaultBlockSizeR, ScryptKdf.DefaultParallelP, KeyBytes),
                RayconfigKdfKind.Pbkdf2Sha256 => Rfc2898DeriveBytes.Pbkdf2(
                    passwordBytes, salt, iterations, HashAlgorithmName.SHA256, KeyBytes),
                _ => throw new ArgumentOutOfRangeException(nameof(kdf)),
            };
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
        }

        try
        {
            var encryptionHeader = kdf == RayconfigKdfKind.Scrypt
                ? new Dictionary<string, object>
                {
                    ["kdf"] = "scrypt",
                    ["n"] = costN,
                    ["r"] = ScryptKdf.DefaultBlockSizeR,
                    ["p"] = ScryptKdf.DefaultParallelP,
                    ["salt"] = Convert.ToHexStringLower(salt),
                    ["iv"] = Convert.ToHexStringLower(iv),
                }
                : new Dictionary<string, object>
                {
                    ["kdf"] = "pbkdf2",
                    ["iterations"] = iterations,
                    ["salt"] = Convert.ToHexStringLower(salt),
                    ["iv"] = Convert.ToHexStringLower(iv),
                };

            var headerObj = new Dictionary<string, object>
            {
                ["schemaVersion"] = 3,
                ["encryption"] = encryptionHeader,
            };

            var compressedHeader = GzipCompress(Utf8NoBom.GetBytes(JsonSerializer.Serialize(headerObj, WriteJsonOptions)));
            var compressedPayload = GzipCompress(Utf8NoBom.GetBytes(payloadJson));

            var ciphertext = new byte[compressedPayload.Length];
            var tag = new byte[TagBytes];
            Aes256GcmEncrypt(key, iv, compressedPayload, ciphertext, tag);

            var output = new byte[Raycfg3Magic.Length + 4 + compressedHeader.Length + ciphertext.Length + tag.Length];
            var offset = 0;
            Raycfg3Magic.CopyTo(output, offset);
            offset += Raycfg3Magic.Length;
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(offset, 4), (uint)compressedHeader.Length);
            offset += 4;
            compressedHeader.CopyTo(output, offset);
            offset += compressedHeader.Length;
            ciphertext.CopyTo(output, offset);
            offset += ciphertext.Length;
            tag.CopyTo(output, offset);
            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static string DecryptRaycfg3(ReadOnlySpan<byte> data, string? password)
    {
        if (string.IsNullOrEmpty(password))
        {
            throw new CryptographicException("A password is required to decrypt this .rayconfig archive.");
        }

        if (data.Length < Raycfg3Magic.Length + 4 + TagBytes)
        {
            throw new InvalidDataException("Truncated .rayconfig archive header.");
        }

        var headerLenU32 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(Raycfg3Magic.Length, 4));
        if (headerLenU32 == 0 || headerLenU32 > MaxHeaderCompressedBytes)
        {
            throw new InvalidDataException($"Invalid .rayconfig header length ({headerLenU32}).");
        }

        var headerLen = (int)headerLenU32;
        var payloadStart = checked(Raycfg3Magic.Length + 4 + headerLen);
        if (payloadStart + TagBytes > data.Length)
        {
            throw new InvalidDataException("Truncated .rayconfig archive body.");
        }

        var headerSlice = data.Slice(Raycfg3Magic.Length + 4, headerLen);
        var headerJsonBytes = IsGzipHeader(headerSlice)
            ? GunzipBounded(headerSlice, MaxHeaderDecompressedBytes)
            : headerSlice.ToArray();

        using var headerDoc = JsonDocument.Parse(headerJsonBytes, ParseJsonOptions);
        var headerRoot = headerDoc.RootElement;
        if (headerRoot.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("Invalid .rayconfig metadata header.");
        }

        if (TryGetPropertyIgnoreCase(headerRoot, "schemaVersion", out var schemaProp)
            && schemaProp.ValueKind == JsonValueKind.Number
            && schemaProp.TryGetInt32(out var schemaVersion)
            && schemaVersion != 3)
        {
            throw new InvalidDataException($"Unsupported .rayconfig schemaVersion {schemaVersion}.");
        }

        if (!TryGetPropertyIgnoreCase(headerRoot, "encryption", out var encProp) || encProp.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException(".rayconfig header is missing 'encryption' metadata.");
        }

        var key = DeriveKeyFromMetadata(encProp, password, out var iv);
        try
        {
            var encryptedBody = data[payloadStart..];
            var ciphertext = encryptedBody[..^TagBytes];
            var tag = encryptedBody[^TagBytes..];
            var plaintext = new byte[ciphertext.Length];

            Aes256GcmDecrypt(key, iv, ciphertext, tag, plaintext);

            var payloadBytes = IsGzipHeader(plaintext)
                ? GunzipBounded(plaintext, MaxPayloadDecompressedBytes)
                : plaintext;
            return Encoding.UTF8.GetString(payloadBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static bool TryDecryptJsonEnvelope(string json, string? password, out string decryptedJson)
    {
        decryptedJson = string.Empty;
        using var doc = JsonDocument.Parse(json, ParseJsonOptions);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return false;

        if (!TryGetPropertyIgnoreCase(root, "ciphertext", out var cipherProp)
            || cipherProp.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        if (!TryGetPropertyIgnoreCase(root, "tag", out var tagProp)
            || tagProp.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        if (string.IsNullOrEmpty(password))
        {
            throw new CryptographicException("A password is required to decrypt this .rayconfig archive.");
        }

        var metaObj = TryGetPropertyIgnoreCase(root, "encryption", out var encObj) && encObj.ValueKind == JsonValueKind.Object
            ? encObj
            : root;

        var key = DeriveKeyFromMetadata(metaObj, password, out var iv);
        try
        {
            var ciphertext = DecodeBytesFlexible(cipherProp.GetString()!, "ciphertext");
            var tag = DecodeBytesFlexible(tagProp.GetString()!, "tag");
            var plaintext = new byte[ciphertext.Length];

            Aes256GcmDecrypt(key, iv, ciphertext, tag, plaintext);

            var payloadBytes = IsGzipHeader(plaintext)
                ? GunzipBounded(plaintext, MaxPayloadDecompressedBytes)
                : plaintext;
            decryptedJson = Encoding.UTF8.GetString(payloadBytes);
            return true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static byte[] DecryptRawEncryptedBlob(ReadOnlySpan<byte> data, string password)
    {
        var salt = data[..16];
        var passwordBytes = Utf8NoBom.GetBytes(password);

        // Try standard salt(16) || iv(16) || ciphertext || tag(16) and salt(16) || iv(12) || ciphertext || tag(16)
        // with both Scrypt (N=16384, r=8, p=1) and PBKDF2-SHA256 (100000 / 600000).
        int[] ivLengths = [16, 12];
        try
        {
            var scryptKey = ScryptKdf.DeriveKey(
                passwordBytes, salt, ScryptKdf.DefaultCostN, ScryptKdf.DefaultBlockSizeR, ScryptKdf.DefaultParallelP, KeyBytes);
            try
            {
                if (TryDecryptRawWithKey(data, scryptKey, ivLengths, out var plain)) return plain;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(scryptKey);
            }

            foreach (var iter in new[] { DefaultPbkdf2Iterations, 100_000 })
            {
                var pbkdf2Key = Rfc2898DeriveBytes.Pbkdf2(passwordBytes, salt, iter, HashAlgorithmName.SHA256, KeyBytes);
                try
                {
                    if (TryDecryptRawWithKey(data, pbkdf2Key, ivLengths, out var plain)) return plain;
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(pbkdf2Key);
                }
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
        }

        throw new CryptographicException("Unable to decrypt .rayconfig archive. The password may be incorrect or the archive is corrupted.");
    }

    private static bool TryDecryptRawWithKey(ReadOnlySpan<byte> data, byte[] key, int[] ivLengths, out byte[] plaintext)
    {
        foreach (var ivLen in ivLengths)
        {
            if (data.Length < 16 + ivLen + TagBytes) continue;
            var iv = data.Slice(16, ivLen);
            var ciphertext = data.Slice(16 + ivLen, data.Length - 16 - ivLen - TagBytes);
            var tag = data[^TagBytes..];
            var candidate = new byte[ciphertext.Length];
            try
            {
                Aes256GcmDecrypt(key, iv, ciphertext, tag, candidate);
                plaintext = candidate;
                return true;
            }
            catch (CryptographicException)
            {
                // Try next candidate layout.
            }
        }

        plaintext = [];
        return false;
    }

    private static byte[] DeriveKeyFromMetadata(JsonElement encObj, string password, out byte[] iv)
    {
        var saltStr = GetRequiredString(encObj, "salt");
        var ivStr = TryGetString(encObj, "iv") ?? TryGetString(encObj, "nonce")
            ?? throw new InvalidDataException(".rayconfig encryption metadata is missing 'iv'/'nonce'.");

        var salt = DecodeBytesFlexible(saltStr, "salt");
        iv = DecodeBytesFlexible(ivStr, "iv");
        if (salt.Length == 0 || iv.Length == 0)
        {
            throw new InvalidDataException(".rayconfig salt and iv must not be empty.");
        }

        var kdfName = (TryGetString(encObj, "kdf") ?? "scrypt").Trim().ToLowerInvariant();
        var passwordBytes = Utf8NoBom.GetBytes(password);
        try
        {
            return kdfName switch
            {
                "scrypt" => ScryptKdf.DeriveKey(
                    passwordBytes,
                    salt,
                    TryGetInt(encObj, "n") ?? ScryptKdf.DefaultCostN,
                    TryGetInt(encObj, "r") ?? ScryptKdf.DefaultBlockSizeR,
                    TryGetInt(encObj, "p") ?? ScryptKdf.DefaultParallelP,
                    KeyBytes),
                "pbkdf2" or "pbkdf2-sha256" or "pbkdf2_sha256" => DerivePbkdf2Checked(
                    passwordBytes,
                    salt,
                    TryGetInt(encObj, "iterations") ?? DefaultPbkdf2Iterations),
                _ => throw new InvalidDataException($"Unsupported .rayconfig KDF '{kdfName}'."),
            };
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
        }
    }

    private static byte[] DerivePbkdf2Checked(byte[] passwordBytes, byte[] salt, int iterations)
    {
        if (iterations < 1 || iterations > MaxPbkdf2Iterations)
        {
            throw new InvalidDataException($"PBKDF2 iterations ({iterations}) must be in [1, {MaxPbkdf2Iterations}].");
        }
        return Rfc2898DeriveBytes.Pbkdf2(passwordBytes, salt, iterations, HashAlgorithmName.SHA256, KeyBytes);
    }

    private static void ExtractFromObject(
        JsonElement obj,
        DateTimeOffset timestamp,
        List<QuicklinkEntry> quicklinks,
        List<SnippetEntry> snippets,
        List<string> warnings,
        HashSet<string> seenQuicklinks,
        HashSet<string> seenSnippets)
    {
        // Unwrap optional container envelopes like { "data": { ... } } or { "export": { ... } }.
        if (TryGetPropertyIgnoreCase(obj, "data", out var dataProp) && dataProp.ValueKind == JsonValueKind.Object)
        {
            ExtractFromObject(dataProp, timestamp, quicklinks, snippets, warnings, seenQuicklinks, seenSnippets);
        }

        if (TryGetPropertyIgnoreCase(obj, "quicklinks", out var qlProp))
        {
            if (qlProp.ValueKind == JsonValueKind.Array)
            {
                ExtractQuicklinksArray(qlProp, timestamp, quicklinks, warnings, seenQuicklinks);
            }
            else if (qlProp.ValueKind == JsonValueKind.Object
                     && TryGetPropertyIgnoreCase(qlProp, "quicklinks", out var nestedQl)
                     && nestedQl.ValueKind == JsonValueKind.Array)
            {
                ExtractQuicklinksArray(nestedQl, timestamp, quicklinks, warnings, seenQuicklinks);
            }
            else
            {
                warnings.Add("Skipped 'quicklinks' property with unexpected JSON structure.");
            }
        }

        if (TryGetPropertyIgnoreCase(obj, "snippets", out var snProp))
        {
            if (snProp.ValueKind == JsonValueKind.Array)
            {
                ExtractSnippetsArray(snProp, timestamp, snippets, warnings, seenSnippets);
            }
            else if (snProp.ValueKind == JsonValueKind.Object
                     && TryGetPropertyIgnoreCase(snProp, "snippets", out var nestedSn)
                     && nestedSn.ValueKind == JsonValueKind.Array)
            {
                ExtractSnippetsArray(nestedSn, timestamp, snippets, warnings, seenSnippets);
            }
            else
            {
                warnings.Add("Skipped 'snippets' property with unexpected JSON structure.");
            }
        }
    }

    private static void ExtractMixedArray(
        JsonElement array,
        DateTimeOffset timestamp,
        List<QuicklinkEntry> quicklinks,
        List<SnippetEntry> snippets,
        List<string> warnings,
        HashSet<string> seenQuicklinks,
        HashSet<string> seenSnippets)
    {
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                warnings.Add($"Skipped non-object entry at index {index}.");
                index++;
                continue;
            }

            if (TryGetString(item, "link") is not null || TryGetString(item, "url") is not null)
            {
                TryParseQuicklink(item, index, timestamp, quicklinks, warnings, seenQuicklinks);
            }
            else if (TryGetString(item, "text") is not null
                     || TryGetString(item, "content") is not null
                     || TryGetString(item, "snippet") is not null)
            {
                TryParseSnippet(item, index, timestamp, snippets, warnings, seenSnippets);
            }
            else
            {
                warnings.Add($"Skipped unrecognized item at index {index} (neither quicklink nor snippet).");
            }

            index++;
        }
    }

    private static void ExtractQuicklinksArray(
        JsonElement array,
        DateTimeOffset timestamp,
        List<QuicklinkEntry> quicklinks,
        List<string> warnings,
        HashSet<string> seenQuicklinks)
    {
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                warnings.Add($"Skipped non-object quicklink at index {index}.");
                index++;
                continue;
            }

            TryParseQuicklink(item, index, timestamp, quicklinks, warnings, seenQuicklinks);
            index++;
        }
    }

    private static void ExtractSnippetsArray(
        JsonElement array,
        DateTimeOffset timestamp,
        List<SnippetEntry> snippets,
        List<string> warnings,
        HashSet<string> seenSnippets)
    {
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                warnings.Add($"Skipped non-object snippet at index {index}.");
                index++;
                continue;
            }

            TryParseSnippet(item, index, timestamp, snippets, warnings, seenSnippets);
            index++;
        }
    }

    private static void TryParseQuicklink(
        JsonElement item,
        int index,
        DateTimeOffset timestamp,
        List<QuicklinkEntry> quicklinks,
        List<string> warnings,
        HashSet<string> seenQuicklinks)
    {
        var name = (TryGetString(item, "name") ?? TryGetString(item, "title"))?.Trim();
        var rawLink = (TryGetString(item, "link") ?? TryGetString(item, "url"))?.Trim();

        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(rawLink))
        {
            warnings.Add($"Skipped quicklink at index {index}: missing required name or link.");
            return;
        }

        var normalizedLink = NormalizeQuicklinkPlaceholders(rawLink);
        var dedupKey = $"{name}\0{normalizedLink}";
        if (!seenQuicklinks.Add(dedupKey))
        {
            warnings.Add($"Skipped duplicate quicklink '{name}'.");
            return;
        }

        var openWith = TryGetString(item, "openWith")?.Trim();
        if (IsMacOsOpenWithIdentifier(openWith))
        {
            warnings.Add($"Cleared platform-specific openWith '{openWith}' on quicklink '{name}' to use Windows default handler.");
            openWith = null;
        }

        var keyword = TryGetString(item, "keyword")?.Trim();
        var alias = TryGetString(item, "alias")?.Trim();
        var enabled = TryGetBool(item, "isEnabled") ?? TryGetBool(item, "enabled") ?? true;
        var iconGlyph = TryGetString(item, "iconGlyph")?.Trim();
        var iconTint = TryGetString(item, "iconTint")?.Trim();

        quicklinks.Add(new QuicklinkEntry
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name,
            Link = normalizedLink,
            OpenWith = string.IsNullOrWhiteSpace(openWith) ? null : openWith,
            Keyword = string.IsNullOrWhiteSpace(keyword) ? null : keyword,
            Alias = string.IsNullOrWhiteSpace(alias) ? null : alias,
            IconGlyph = string.IsNullOrWhiteSpace(iconGlyph) ? null : iconGlyph,
            IconTint = string.IsNullOrWhiteSpace(iconTint) ? null : iconTint,
            IsEnabled = enabled,
            ShowInLauncher = true,
            CreatedAt = timestamp,
            UpdatedAt = timestamp,
        });
    }

    private static void TryParseSnippet(
        JsonElement item,
        int index,
        DateTimeOffset timestamp,
        List<SnippetEntry> snippets,
        List<string> warnings,
        HashSet<string> seenSnippets)
    {
        var name = (TryGetString(item, "name") ?? TryGetString(item, "title"))?.Trim();
        var content = TryGetString(item, "text") ?? TryGetString(item, "content") ?? TryGetString(item, "snippet");

        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrEmpty(content))
        {
            warnings.Add($"Skipped snippet at index {index}: missing required name or text.");
            return;
        }

        var keyword = TryGetString(item, "keyword")?.Trim();
        var dedupKey = $"{name}\0{keyword ?? string.Empty}\0{content}";
        if (!seenSnippets.Add(dedupKey))
        {
            warnings.Add($"Skipped duplicate snippet '{name}'.");
            return;
        }

        var enabled = TryGetBool(item, "enabled") ?? TryGetBool(item, "isEnabled") ?? true;
        var autoExpand = TryGetBool(item, "autoExpand") ?? TryGetBool(item, "auto_expand") ?? !string.IsNullOrWhiteSpace(keyword);
        var shortcut = TryGetString(item, "shortcut")?.Trim();

        var tags = new List<string>();
        if (TryGetPropertyIgnoreCase(item, "tags", out var tagsProp) && tagsProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var tagElem in tagsProp.EnumerateArray())
            {
                if (tagElem.ValueKind == JsonValueKind.String)
                {
                    var t = tagElem.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(t)) tags.Add(t);
                }
            }
        }

        snippets.Add(new SnippetEntry
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name,
            Content = content,
            Keyword = string.IsNullOrWhiteSpace(keyword) ? null : keyword,
            Enabled = enabled,
            AutoExpand = autoExpand,
            Shortcut = string.IsNullOrWhiteSpace(shortcut) ? null : shortcut,
            Tags = tags,
            CreatedAt = timestamp,
            UpdatedAt = timestamp,
        });
    }

    private static string NormalizeQuicklinkPlaceholders(string link)
    {
        // Convert shorthand `{Query=default}` to Winstinct's `{argument name="Query" default="default"}`.
        return QueryWithDefaultRegex().Replace(link, match =>
        {
            var defaultVal = match.Groups[1].Value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
            return $"{{argument name=\"Query\" default=\"{defaultVal}\"}}";
        });
    }

    private static bool IsMacOsOpenWithIdentifier(string? openWith)
    {
        if (string.IsNullOrWhiteSpace(openWith)) return false;
        return openWith.EndsWith(".app", StringComparison.OrdinalIgnoreCase)
            || openWith.StartsWith("/Applications/", StringComparison.OrdinalIgnoreCase)
            || openWith.StartsWith("/System/", StringComparison.OrdinalIgnoreCase)
            || (openWith.Contains('.') && !openWith.Contains('\\') && !openWith.Contains('/')
                && (openWith.StartsWith("com.", StringComparison.OrdinalIgnoreCase)
                    || openWith.StartsWith("org.", StringComparison.OrdinalIgnoreCase)
                    || openWith.StartsWith("io.", StringComparison.OrdinalIgnoreCase)
                    || openWith.StartsWith("net.", StringComparison.OrdinalIgnoreCase)));
    }

    // ==================== AES-256-GCM (NIST SP 800-38D, supports both 12-byte & arbitrary-length IVs) ====================

    internal static void Aes256GcmEncrypt(
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> plaintext,
        Span<byte> ciphertext,
        Span<byte> tag,
        ReadOnlySpan<byte> associatedData = default)
    {
        if (key.Length != KeyBytes) throw new ArgumentException("AES-256-GCM requires a 32-byte key.", nameof(key));
        if (tag.Length != TagBytes) throw new ArgumentException("AES-256-GCM requires a 16-byte tag.", nameof(tag));
        if (ciphertext.Length != plaintext.Length) throw new ArgumentException("Ciphertext buffer must match plaintext length.", nameof(ciphertext));

        if (nonce.Length == 12)
        {
            using var gcm = new AesGcm(key, TagBytes);
            gcm.Encrypt(nonce, plaintext, ciphertext, tag, associatedData);
            return;
        }

        Aes256GcmPureEncrypt(key, nonce, plaintext, ciphertext, tag, associatedData);
    }

    internal static void Aes256GcmDecrypt(
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> ciphertext,
        ReadOnlySpan<byte> tag,
        Span<byte> plaintext,
        ReadOnlySpan<byte> associatedData = default)
    {
        if (key.Length != KeyBytes) throw new ArgumentException("AES-256-GCM requires a 32-byte key.", nameof(key));
        if (tag.Length != TagBytes) throw new CryptographicException("Invalid AES-GCM authentication tag length.");
        if (plaintext.Length != ciphertext.Length) throw new ArgumentException("Plaintext buffer must match ciphertext length.", nameof(plaintext));

        if (nonce.Length == 12)
        {
            using var gcm = new AesGcm(key, TagBytes);
            gcm.Decrypt(nonce, ciphertext, tag, plaintext, associatedData);
            return;
        }

        Aes256GcmPureDecrypt(key, nonce, ciphertext, tag, plaintext, associatedData);
    }

    internal static void Aes256GcmPureEncrypt(
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> plaintext,
        Span<byte> ciphertext,
        Span<byte> tag,
        ReadOnlySpan<byte> associatedData = default)
    {
        if (nonce.IsEmpty) throw new ArgumentException("Nonce cannot be empty.", nameof(nonce));

        using var aes = CreateAesEcb(key);
        Span<byte> zero = stackalloc byte[16];
        Span<byte> h = stackalloc byte[16];
        aes.EncryptEcb(zero, h, PaddingMode.None);

        Span<byte> j0 = stackalloc byte[16];
        ComputeJ0(h, nonce, j0);

        Span<byte> icb = stackalloc byte[16];
        j0.CopyTo(icb);
        IncrementCounter32(icb);

        Gctr(aes, icb, plaintext, ciphertext);

        Span<byte> s = stackalloc byte[16];
        Ghash(h, associatedData, ciphertext, s);

        Span<byte> eJ0 = stackalloc byte[16];
        aes.EncryptEcb(j0, eJ0, PaddingMode.None);
        for (var i = 0; i < 16; i++)
        {
            tag[i] = (byte)(eJ0[i] ^ s[i]);
        }
    }

    internal static void Aes256GcmPureDecrypt(
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> ciphertext,
        ReadOnlySpan<byte> tag,
        Span<byte> plaintext,
        ReadOnlySpan<byte> associatedData = default)
    {
        if (nonce.IsEmpty) throw new CryptographicException("AES-GCM nonce cannot be empty.");

        using var aes = CreateAesEcb(key);
        Span<byte> zero = stackalloc byte[16];
        Span<byte> h = stackalloc byte[16];
        aes.EncryptEcb(zero, h, PaddingMode.None);

        Span<byte> j0 = stackalloc byte[16];
        ComputeJ0(h, nonce, j0);

        Span<byte> s = stackalloc byte[16];
        Ghash(h, associatedData, ciphertext, s);

        Span<byte> eJ0 = stackalloc byte[16];
        aes.EncryptEcb(j0, eJ0, PaddingMode.None);

        Span<byte> expectedTag = stackalloc byte[16];
        for (var i = 0; i < 16; i++)
        {
            expectedTag[i] = (byte)(eJ0[i] ^ s[i]);
        }

        if (!CryptographicOperations.FixedTimeEquals(tag, expectedTag))
        {
            plaintext.Clear();
            throw new AuthenticationTagMismatchException("AES-256-GCM authentication tag verification failed.");
        }

        Span<byte> icb = stackalloc byte[16];
        j0.CopyTo(icb);
        IncrementCounter32(icb);
        Gctr(aes, icb, ciphertext, plaintext);
    }

    private static Aes CreateAesEcb(ReadOnlySpan<byte> key)
    {
        var aes = Aes.Create();
        aes.KeySize = 256;
        aes.Key = key.ToArray();
        return aes;
    }

    private static void ComputeJ0(ReadOnlySpan<byte> h, ReadOnlySpan<byte> nonce, Span<byte> j0)
    {
        if (nonce.Length == 12)
        {
            nonce.CopyTo(j0);
            j0[12] = 0;
            j0[13] = 0;
            j0[14] = 0;
            j0[15] = 1;
        }
        else
        {
            // NIST SP 800-38D §7.1: J0 = GHASH_H(IV || 0^(s+64) || [len(IV)]_64)
            Ghash(h, ReadOnlySpan<byte>.Empty, nonce, j0);
        }
    }

    private static void Gctr(Aes aes, Span<byte> counterBlock, ReadOnlySpan<byte> input, Span<byte> output)
    {
        Span<byte> keystream = stackalloc byte[16];
        var offset = 0;
        while (offset < input.Length)
        {
            aes.EncryptEcb(counterBlock, keystream, PaddingMode.None);
            var chunk = Math.Min(16, input.Length - offset);
            for (var i = 0; i < chunk; i++)
            {
                output[offset + i] = (byte)(input[offset + i] ^ keystream[i]);
            }
            IncrementCounter32(counterBlock);
            offset += chunk;
        }
    }

    private static void IncrementCounter32(Span<byte> block)
    {
        var counter = BinaryPrimitives.ReadUInt32BigEndian(block.Slice(12, 4));
        BinaryPrimitives.WriteUInt32BigEndian(block.Slice(12, 4), unchecked(counter + 1));
    }

    private static void Ghash(ReadOnlySpan<byte> h, ReadOnlySpan<byte> aad, ReadOnlySpan<byte> data, Span<byte> output)
    {
        var hHi = BinaryPrimitives.ReadUInt64BigEndian(h[..8]);
        var hLo = BinaryPrimitives.ReadUInt64BigEndian(h[8..16]);
        ulong yHi = 0;
        ulong yLo = 0;

        GhashUpdate(aad, hHi, hLo, ref yHi, ref yLo);
        GhashUpdate(data, hHi, hLo, ref yHi, ref yLo);

        yHi ^= (ulong)aad.Length * 8UL;
        yLo ^= (ulong)data.Length * 8UL;
        Gf128Multiply(ref yHi, ref yLo, hHi, hLo);

        BinaryPrimitives.WriteUInt64BigEndian(output[..8], yHi);
        BinaryPrimitives.WriteUInt64BigEndian(output[8..16], yLo);
    }

    private static void GhashUpdate(ReadOnlySpan<byte> bytes, ulong hHi, ulong hLo, ref ulong yHi, ref ulong yLo)
    {
        var offset = 0;
        Span<byte> padded = stackalloc byte[16];
        while (offset < bytes.Length)
        {
            var remaining = bytes.Length - offset;
            if (remaining >= 16)
            {
                yHi ^= BinaryPrimitives.ReadUInt64BigEndian(bytes.Slice(offset, 8));
                yLo ^= BinaryPrimitives.ReadUInt64BigEndian(bytes.Slice(offset + 8, 8));
                offset += 16;
            }
            else
            {
                padded.Clear();
                bytes[offset..].CopyTo(padded);
                yHi ^= BinaryPrimitives.ReadUInt64BigEndian(padded[..8]);
                yLo ^= BinaryPrimitives.ReadUInt64BigEndian(padded[8..16]);
                offset = bytes.Length;
            }

            Gf128Multiply(ref yHi, ref yLo, hHi, hLo);
        }
    }

    private static void Gf128Multiply(ref ulong xHi, ref ulong xLo, ulong yHi, ulong yLo)
    {
        ulong zHi = 0;
        ulong zLo = 0;
        var vHi = yHi;
        var vLo = yLo;

        for (var i = 0; i < 64; i++)
        {
            if ((xHi & (1UL << (63 - i))) != 0)
            {
                zHi ^= vHi;
                zLo ^= vLo;
            }
            var lsb = (vLo & 1UL) != 0;
            vLo = (vLo >> 1) | (vHi << 63);
            vHi >>= 1;
            if (lsb) vHi ^= 0xE100_0000_0000_0000UL;
        }

        for (var i = 0; i < 64; i++)
        {
            if ((xLo & (1UL << (63 - i))) != 0)
            {
                zHi ^= vHi;
                zLo ^= vLo;
            }
            var lsb = (vLo & 1UL) != 0;
            vLo = (vLo >> 1) | (vHi << 63);
            vHi >>= 1;
            if (lsb) vHi ^= 0xE100_0000_0000_0000UL;
        }

        xHi = zHi;
        xLo = zLo;
    }

    // ==================== Helpers ====================

    private static bool IsGzipHeader(ReadOnlySpan<byte> data) =>
        data.Length >= 2 && data[0] == 0x1F && data[1] == 0x8B;

    private static ReadOnlySpan<byte> TrimBomAndWhitespace(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
        {
            data = data[3..];
        }
        var i = 0;
        while (i < data.Length && data[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
        {
            i++;
        }
        return data[i..];
    }

    private static byte[] GzipCompress(byte[] input)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        {
            gz.Write(input, 0, input.Length);
        }
        return ms.ToArray();
    }

    private static byte[] GunzipBounded(ReadOnlySpan<byte> compressed, int maxOutputBytes)
    {
        using var input = new MemoryStream(compressed.ToArray());
        using var gz = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = new byte[16 * 1024];
        long total = 0;
        while (true)
        {
            var read = gz.Read(buffer, 0, buffer.Length);
            if (read == 0) break;
            total += read;
            if (total > maxOutputBytes)
            {
                throw new BackupSecurityException(
                    $"Decompressed .rayconfig payload exceeds maximum allowed size of {maxOutputBytes} bytes.");
            }
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private static byte[] DecodeBytesFlexible(string encoded, string fieldName)
    {
        var trimmed = encoded.Trim();
        if (trimmed.Length > 0 && (trimmed.Length & 1) == 0 && IsHexString(trimmed))
        {
            return Convert.FromHexString(trimmed);
        }

        try
        {
            return Convert.FromBase64String(trimmed);
        }
        catch (FormatException ex)
        {
            throw new InvalidDataException($"Invalid hex or base64 encoding in '{fieldName}'.", ex);
        }
    }

    private static bool IsHexString(string s)
    {
        foreach (var c in s)
        {
            if (!Uri.IsHexDigit(c)) return false;
        }
        return true;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in obj.EnumerateObject())
            {
                if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }
        }
        value = default;
        return false;
    }

    private static string GetRequiredString(JsonElement obj, string name) =>
        TryGetString(obj, name) ?? throw new InvalidDataException($"Missing required string field '{name}'.");

    private static string? TryGetString(JsonElement obj, string name) =>
        TryGetPropertyIgnoreCase(obj, name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static int? TryGetInt(JsonElement obj, string name) =>
        TryGetPropertyIgnoreCase(obj, name, out var prop)
        && prop.ValueKind == JsonValueKind.Number
        && prop.TryGetInt32(out var val)
            ? val
            : null;

    private static bool? TryGetBool(JsonElement obj, string name) =>
        TryGetPropertyIgnoreCase(obj, name, out var prop)
        && prop.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? prop.GetBoolean()
            : null;

    [GeneratedRegex(@"\{Query=([^{}]+)\}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QueryWithDefaultRegex();
}
