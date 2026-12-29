namespace Winstinct.Core.Launcher;

/// <summary>Compatibility entry point for best-effort writes from the Windows host.</summary>
public static class AtomicFile
{
    public static void WriteAllText(string path, string contents) =>
        FileSystemSafety.TryWriteTextAtomically(path, contents);
}
