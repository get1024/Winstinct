using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Winstinct.Core.Launcher;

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
            var map = LoadLocked();
            return map.TryGetValue(key.Trim(), out var val) && !string.IsNullOrEmpty(val) ? val : null;
        }
    }

    public static void Set(string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        lock (Gate)
        {
            var map = LoadLocked();
            var k = key.Trim();
            if (string.IsNullOrEmpty(value)) map.Remove(k);
            else map[k] = value;
            SaveLocked(map);
        }
    }

    public static void Remove(string key) => Set(key, null);

    public static IReadOnlyCollection<string> ListKeys()
    {
        lock (Gate)
        {
            return LoadLocked().Keys.ToArray();
        }
    }

    /// <summary>
    /// Merges DPAPI-encrypted secrets from a legacy Spotright <c>secrets.dpapi</c> file into the
    /// current vault, preserving any keys already saved in Winstinct.
    /// </summary>
    public static void MergeFromLegacyFile(string legacyVaultPath, string targetVaultPath)
    {
        if (string.IsNullOrWhiteSpace(legacyVaultPath) || !File.Exists(legacyVaultPath)) return;
        lock (Gate)
        {
            var legacyMap = LoadFromPathLocked(legacyVaultPath);
            if (legacyMap.Count == 0) return;

            var targetMap = LoadFromPathLocked(targetVaultPath);
            var changed = false;
            foreach (var (k, v) in legacyMap)
            {
                if (!targetMap.TryGetValue(k, out var existing) || string.IsNullOrEmpty(existing))
                {
                    targetMap[k] = v;
                    changed = true;
                }
            }

            if (changed)
            {
                SaveToPathLocked(targetVaultPath, targetMap);
            }
        }
    }

    private static Dictionary<string, string> LoadLocked() => LoadFromPathLocked(VaultPath);

    private static Dictionary<string, string> LoadFromPathLocked(string path)
    {
        try
        {
            if (!File.Exists(path)) return new(StringComparer.OrdinalIgnoreCase);
            var protectedBytes = File.ReadAllBytes(path);
            if (protectedBytes.Length == 0) return new(StringComparer.OrdinalIgnoreCase);
            var plain = Unprotect(protectedBytes);
            if (plain is null) return new(StringComparer.OrdinalIgnoreCase);
            var json = Encoding.UTF8.GetString(plain);
            Array.Clear(plain);
            var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            return parsed is null
                ? new(StringComparer.OrdinalIgnoreCase)
                : new(parsed, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static void SaveLocked(Dictionary<string, string> map) => SaveToPathLocked(VaultPath, map);

    private static void SaveToPathLocked(string path, Dictionary<string, string> map)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var plain = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(map));
        try
        {
            var encrypted = Protect(plain);
            if (encrypted is null) return;
            var tmp = path + ".tmp";
            File.WriteAllBytes(tmp, encrypted);
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            Array.Clear(plain);
        }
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

    private static byte[]? Protect(byte[] plain)
    {
        var handle = GCHandle.Alloc(plain, GCHandleType.Pinned);
        try
        {
            var input = new DATA_BLOB { cbData = plain.Length, pbData = handle.AddrOfPinnedObject() };
            if (!CryptProtectData(ref input, "WinstinctVault", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out var output))
                return null;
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

    private static byte[]? Unprotect(byte[] encrypted)
    {
        var handle = GCHandle.Alloc(encrypted, GCHandleType.Pinned);
        try
        {
            var input = new DATA_BLOB { cbData = encrypted.Length, pbData = handle.AddrOfPinnedObject() };
            if (!CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out var output))
                return null;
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
