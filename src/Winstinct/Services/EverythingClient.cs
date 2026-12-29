using System.Runtime.InteropServices;
using System.Text;
using Winstinct.Core.Files;

namespace Winstinct.Services;

/// <summary>Why a file search could not answer.</summary>
public enum EverythingStatus { Ready, NotRunning, Indexing, Failed }

public sealed record EverythingAnswer(EverythingStatus Status, IReadOnlyList<FileSearchResult> Results);

/// <summary>
/// File search through voidtools Everything's IPC, via its MIT-licensed SDK DLL. Everything keeps the
/// NTFS index current in real time from the USN journal.
/// The SDK keeps process-wide state. Queries and run-count updates share one gate across all clients.
/// </summary>
public sealed class EverythingClient
{
    private const uint RequestFullPath = 0x4, RequestSize = 0x10, RequestDateModified = 0x40;
    private const uint SortNameAscending = 1, SortDateModifiedDescending = 14;
    private const uint ErrorIpc = 2;

    private static readonly SemaphoreSlim Gate = new(1, 1);

    public Task<EverythingAnswer> SearchAsync(string search, int max, bool newestFirst, CancellationToken token) =>
        RunSerializedAsync(() => Query(search, max, newestFirst, token), token);

    /// <summary>Tells Everything a file was opened, so its own Run Count sort learns too.</summary>
    public void RecordRun(string path) => _ = RunSerializedAsync(() =>
    {
        try { return Native.Everything_IncRunCountFromFileNameW(path); }
        catch (Exception e) when (IsSdkUnavailable(e)) { return 0u; }
    }, CancellationToken.None);

    private static async Task<T> RunSerializedAsync<T>(Func<T> action, CancellationToken token)
    {
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try { return await Task.Run(action, token).ConfigureAwait(false); }
        finally { Gate.Release(); }
    }

    private static bool IsSdkUnavailable(Exception e) =>
        e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException;

    private static EverythingAnswer Query(string search, int max, bool newestFirst, CancellationToken token)
    {
        try
        {
            Native.Everything_Reset();
            Native.Everything_SetSearchW(search);
            Native.Everything_SetRequestFlags(RequestFullPath | RequestSize | RequestDateModified);
            Native.Everything_SetSort(newestFirst ? SortDateModifiedDescending : SortNameAscending);
            Native.Everything_SetMax((uint)max);
            if (!Native.Everything_QueryW(true))
            {
                var error = Native.Everything_GetLastError();
                return new EverythingAnswer(error == ErrorIpc ? EverythingStatus.NotRunning : EverythingStatus.Failed, []);
            }
            if (!Native.Everything_IsDBLoaded()) return new EverythingAnswer(EverythingStatus.Indexing, []);

            var count = Native.Everything_GetNumResults();
            var results = new List<FileSearchResult>((int)count);
            var buffer = new StringBuilder(1024);
            for (uint i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                buffer.Clear();
                var written = Native.Everything_GetResultFullPathNameW(i, buffer, (uint)buffer.Capacity);
                // Never pass a truncated path to a file action.
                while (written >= buffer.Capacity - 1 && buffer.Capacity < 32768)
                {
                    buffer.Clear();
                    buffer.EnsureCapacity(Math.Min(buffer.Capacity * 2, 32768));
                    written = Native.Everything_GetResultFullPathNameW(i, buffer, (uint)buffer.Capacity);
                }
                if (written >= buffer.Capacity - 1) continue;
                var path = buffer.ToString();
                if (path.Length == 0) continue;
                long? size = Native.Everything_GetResultSize(i, out var bytes) && bytes >= 0 ? bytes : null;
                DateTimeOffset? modified = Native.Everything_GetResultDateModified(i, out var fileTime) && fileTime > 0
                    ? DateTimeOffset.FromFileTime(fileTime) : null;
                results.Add(new FileSearchResult(path, Native.Everything_IsFolderResult(i), size, modified));
            }
            return new EverythingAnswer(EverythingStatus.Ready, results);
        }
        catch (Exception e) when (IsSdkUnavailable(e))
        {
            return new EverythingAnswer(EverythingStatus.Failed, []);
        }
    }

    /// <summary>The installed Everything.exe, for the Start Everything action.</summary>
    public static string? FindInstallation()
    {
        string[] candidates =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Everything", "Everything.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Everything", "Everything.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Everything", "Everything.exe"),
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    private static class Native
    {
        private const string Dll = "Everything64.dll";

        static Native()
        {
            NativeLibrary.SetDllImportResolver(typeof(Native).Assembly, (name, assembly, path) =>
            {
                if (name != Dll) return IntPtr.Zero;
                var file = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "EverythingARM64.dll" : Dll;
                return NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, file));
            });
        }

        [DllImport(Dll, CharSet = CharSet.Unicode)] public static extern void Everything_SetSearchW(string search);
        [DllImport(Dll)] public static extern void Everything_SetRequestFlags(uint flags);
        [DllImport(Dll)] public static extern void Everything_SetSort(uint sort);
        [DllImport(Dll)] public static extern void Everything_SetMax(uint max);
        [DllImport(Dll)] public static extern bool Everything_QueryW(bool wait);
        [DllImport(Dll)] public static extern uint Everything_GetLastError();
        [DllImport(Dll)] public static extern bool Everything_IsDBLoaded();
        [DllImport(Dll)] public static extern uint Everything_GetNumResults();
        [DllImport(Dll, CharSet = CharSet.Unicode)] public static extern uint Everything_GetResultFullPathNameW(uint index, StringBuilder buffer, uint size);
        [DllImport(Dll)] public static extern bool Everything_IsFolderResult(uint index);
        [DllImport(Dll)] public static extern bool Everything_GetResultSize(uint index, out long size);
        [DllImport(Dll)] public static extern bool Everything_GetResultDateModified(uint index, out long fileTime);
        [DllImport(Dll)] public static extern void Everything_Reset();
        [DllImport(Dll, CharSet = CharSet.Unicode)] public static extern uint Everything_IncRunCountFromFileNameW(string path);
    }
}
