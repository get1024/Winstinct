using System.Runtime.InteropServices;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace Spotright.Services;

/// <summary>Clipboard writes and the Recycle Bin, the two file effects the palette's actions need.</summary>
public static class FileEffects
{
    public static void CopyText(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
        Clipboard.Flush();
    }

    /// <summary>The item itself, as Explorer's Copy puts it, plus its path as text.</summary>
    public static async Task CopyFileAsync(string path, bool isFolder)
    {
        IStorageItem item = isFolder
            ? await StorageFolder.GetFolderFromPathAsync(path)
            : await StorageFile.GetFileFromPathAsync(path);
        var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
        package.SetStorageItems([item]);
        package.SetText(path);
        Clipboard.SetContent(package);
        Clipboard.Flush();
    }

    /// <summary>Sends the file to the Recycle Bin silently; undoable, so no confirmation prompt is shown.</summary>
    public static bool Recycle(string path)
    {
        var operation = new SHFILEOPSTRUCT
        {
            wFunc = 3, // FO_DELETE
            pFrom = path + "\0\0",
            fFlags = 0x0040 | 0x0010 | 0x0004 | 0x0400, // ALLOWUNDO | NOCONFIRMATION | SILENT | NOERRORUI
        };
        return SHFileOperation(ref operation) == 0 && !operation.fAnyOperationsAborted;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT operation);
}
