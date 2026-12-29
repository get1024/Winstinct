using System.Runtime.InteropServices;
using System.Text.Json;
using Winstinct.Core;

namespace Winstinct.Services;

/// <summary>
/// Per-user Windows DPAPI (<c>CryptProtectData</c>) encrypted secret store for AI API keys,
/// MCP OAuth tokens, and Cloud Sync passphrases. Secrets never touch <c>settings.json</c>.
/// </summary>
public static class SecretVault
{
    private static readonly Lock Gate = new();
    private static string VaultPath => Path.Combine(AppPaths.Root, "secrets.dpapi");

    public static bool Has(string key) => !string.IsNullOrEmpty(Get(key));

    public static string? Get(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        lock (Gate)
        {
            return LoadLocked(VaultPath)?.GetValueOrDefault(key.Trim()) is { Length: > 0 } value ? value : null;
        }
    }

    public static void Set(string key, string? value)
    {
        if (!TrySet(VaultPath, key, value)) Log.Write("Could not update the secret vault. Existing data was preserved.");
    }

    internal static bool TrySet(string path, string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(key)) return true;
        lock (Gate)
        {
            if (LoadLocked(path) is not { } map) return false;
            if (string.IsNullOrEmpty(value)) map.Remove(key.Trim());
            else map[key.Trim()] = value;
            try { SaveLocked(path, map); return true; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    public static void Remove(string key) => Set(key, null);

    /// <summary>Keep target keys and propagate failures so migration can retry without writing a success marker.</summary>
    public static void MergeFromLegacyFile(string legacyVaultPath, string targetVaultPath)
    {
        lock (Gate)
        {
            var legacy = LoadLocked(legacyVaultPath) ?? throw new IOException("Cannot read the legacy secret vault.");
            if (legacy.Count == 0) return;
            var target = LoadLocked(targetVaultPath) ?? throw new IOException("Cannot read the target secret vault.");
            var changed = false;
            foreach (var (key, value) in legacy)
            {
                if (!string.IsNullOrEmpty(target.GetValueOrDefault(key))) continue;
                target[key] = value;
                changed = true;
            }
            if (changed) SaveLocked(targetVaultPath, target);
        }
    }

    // A missing vault may be created. An unreadable vault must never be replaced.
    private static Dictionary<string, string>? LoadLocked(string path)
    {
        try
        {
            var encrypted = File.ReadAllBytes(path);
            if (encrypted.Length == 0 || Transform(encrypted, protect: false) is not { } plain) return null;
            try
            {
                var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(plain);
                return parsed is null ? null : new(parsed, StringComparer.OrdinalIgnoreCase);
            }
            finally { Array.Clear(plain); }
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
        {
            return null;
        }
    }

    private static void SaveLocked(string path, Dictionary<string, string> map)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(map);
        try
        {
            var encrypted = Transform(plain, protect: true) ?? throw new IOException("Cannot protect the secret vault.");
            FileSystemSafety.WriteBytesAtomically(path, encrypted);
        }
        finally { Array.Clear(plain); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DATA_BLOB pDataIn,
        string? szDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        IntPtr ppszDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static byte[]? Transform(byte[] data, bool protect)
    {
        var handle = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            var input = new DATA_BLOB { cbData = data.Length, pbData = handle.AddrOfPinnedObject() };
            var ok = protect
                ? CryptProtectData(ref input, "WinstinctVault", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out var output)
                : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out output);
            if (!ok) return null;
            try
            {
                var result = new byte[output.cbData];
                Marshal.Copy(output.pbData, result, 0, output.cbData);
                return result;
            }
            finally
            {
                if (output.pbData != IntPtr.Zero) LocalFree(output.pbData);
            }
        }
        finally
        {
            handle.Free();
        }
    }
}
