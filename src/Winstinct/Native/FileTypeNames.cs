using System.Runtime.InteropServices;

namespace Winstinct.Native;

/// <summary>Explorer's own type names (“PDF Document”), read from the extension without touching the disk.</summary>
internal static class FileTypeNames
{
    private static readonly Dictionary<string, string> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static string Describe(string path, bool isFolder)
    {
        var key = isFolder ? "<folder>" : Path.GetExtension(path);
        if (Cache.TryGetValue(key, out var cached)) return cached;
        var info = new SHFILEINFO();
        const uint TypeName = 0x400, UseFileAttributes = 0x10;
        var attributes = isFolder ? 0x10u : 0x80u; // FILE_ATTRIBUTE_DIRECTORY : FILE_ATTRIBUTE_NORMAL
        var name = SHGetFileInfo(isFolder ? "folder" : "file" + key, attributes, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(),
            TypeName | UseFileAttributes) != IntPtr.Zero && info.szTypeName.Length > 0
            ? info.szTypeName
            : key.TrimStart('.').ToUpperInvariant();
        Cache[key] = name;
        return name;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref SHFILEINFO info, uint size, uint flags);
}
