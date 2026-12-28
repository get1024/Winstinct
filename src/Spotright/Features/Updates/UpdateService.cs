using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia.Threading;
using Spotright.Core.Updates;
using Spotright.Services;

namespace Spotright.Features.Updates;

/// <summary>Outcome returned from a GitHub Releases update check.</summary>
public sealed record UpdateCheckOutcome(
    bool Succeeded,
    bool UpdateAvailable,
    AppVersion CurrentVersion,
    UpdateReleaseManifest? LatestRelease = null,
    string? Error = null);

/// <summary>Live stage of an in-app Spotright update download and verification pipeline.</summary>
public enum UpdateDownloadStage
{
    FetchingChecksums,
    DownloadingInstaller,
    VerifyingChecksum,
    VerifyingSignature,
    Ready,
}

/// <summary>Progress snapshot reported while downloading and verifying a Spotright installer.</summary>
public sealed record UpdateDownloadProgress(
    UpdateDownloadStage Stage,
    long BytesReceived,
    long TotalBytes,
    string StatusText);

/// <summary>A verified installer package staged locally and cleared for silent installation.</summary>
public sealed record VerifiedUpdatePackage(
    UpdateReleaseManifest Manifest,
    string InstallerPath,
    string Sha256Hex,
    AuthenticodeResult Signature,
    SignatureTrustDecision TrustDecision);

/// <summary>
/// Non-blocking GitHub Releases update checker, SHA-256 + Authenticode verifier, and silent Inno Setup
/// in-app updater for Spotright.
/// </summary>
public static class UpdateService
{
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/get1024/Spotright/releases/latest";
    public const string ReleasesPageUrl = "https://github.com/get1024/Spotright/releases";

    private const int MaxRedirects = 5;

    private static readonly UpdateSchedule DefaultSchedule = new();
    private static readonly HttpClient ApiHttp = CreateApiHttpClient();
    private static readonly HttpClient DownloadHttp = CreateDownloadHttpClient();

    private static UpdateReleaseManifest? _latestAvailable;

    /// <summary>The newest eligible release detected in this session, if newer than the running version.</summary>
    public static UpdateReleaseManifest? LatestAvailable => _latestAvailable;

    /// <summary>Raised whenever <see cref="LatestAvailable"/> changes.</summary>
    public static event Action<UpdateReleaseManifest?>? UpdateAvailableChanged;

    /// <summary>Returns the current running Spotright <see cref="AppVersion"/> from assembly informational metadata.</summary>
    public static AppVersion GetCurrentVersion()
    {
        var asm = Assembly.GetExecutingAssembly();
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info) && AppVersion.TryParse(info, out var parsed) && parsed is not null)
        {
            // Strip .NET SDK SourceRevisionId (+<git-sha>) metadata so UI shows crisp SemVer (e.g. 1.0.0).
            return new AppVersion(parsed.Major, parsed.Minor, parsed.Patch, parsed.PreRelease);
        }

        var v = asm.GetName().Version;
        if (v is not null)
        {
            return new AppVersion(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build));
        }

        return new AppVersion(1, 0, 0);
    }

    /// <summary>Returns the Windows architecture RID (<c>win-x64</c> or <c>win-arm64</c>) for asset matching.</summary>
    public static string GetCurrentRid() =>
        RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64";

    /// <summary>Deletes previously staged installer files left behind in <see cref="AppPaths.UpdatesDir"/>.</summary>
    public static void CleanupOldDownloads()
    {
        try
        {
            if (!Directory.Exists(AppPaths.UpdatesDir)) return;
            foreach (var entry in Directory.EnumerateFileSystemEntries(AppPaths.UpdatesDir))
            {
                try
                {
                    if (Directory.Exists(entry)) Directory.Delete(entry, recursive: true);
                    else File.Delete(entry);
                }
                catch
                {
                    // Ignore files still locked by a finishing installer.
                }
            }
        }
        catch
        {
            // Never fail app startup on temp cleanup.
        }
    }

    /// <summary>
    /// Checks GitHub Releases for a newer version of Spotright.
    /// Background checks (<paramref name="manual"/> = false) obey the 12-hour cadence and fail silently offline.
    /// Manual checks query immediately and open <see cref="UpdateWindow"/> for one-click in-app updates when newer.
    /// </summary>
    public static async Task<UpdateCheckOutcome> CheckForUpdatesAsync(
        AppCore core,
        bool manual,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(core);

        var current = GetCurrentVersion();
        var now = DateTimeOffset.UtcNow;

        if (!manual && !DefaultSchedule.IsCheckDue(core.Onboarding.LastUpdateCheckUtc, now))
        {
            return new UpdateCheckOutcome(Succeeded: true, UpdateAvailable: _latestAvailable is not null, CurrentVersion: current, LatestRelease: _latestAvailable);
        }

        if (manual)
        {
            Notify(core, "\uE895", L.CheckForUpdates, L.T("Checking for Spotright updates…", "正在检查 Spotright 更新…"), isError: false);
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
            request.Headers.UserAgent.ParseAdd("Spotright");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            using var response = await ApiHttp.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var statusErr = $"HTTP {(int)response.StatusCode}";
                Log.Write($"Update check returned {statusErr}");
                if (manual)
                {
                    Notify(core, "\uE7BA", L.CheckForUpdates,
                        L.T($"Could not reach GitHub Releases ({statusErr}).", $"无法连接更新服务器（{statusErr}）。"),
                        isError: true);
                }
                return new UpdateCheckOutcome(Succeeded: false, UpdateAvailable: false, CurrentVersion: current, Error: statusErr);
            }

            var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var manifest = GitHubReleaseParser.Parse(json, GetCurrentRid());
            core.Onboarding.RecordUpdateCheck(DateTimeOffset.UtcNow);

            var eligible = !manifest.IsDraft && (!manifest.IsPreRelease || current.IsPreRelease);
            var isNewer = eligible && manifest.Version > current;

            if (isNewer)
            {
                SetLatestAvailable(manifest);
                if (manual)
                {
                    Dispatcher.UIThread.Post(() => UpdateWindow.ShowOrFocus(core, manifest, current));
                }
                else if (!core.Onboarding.IsUpdateDismissed(manifest.Version))
                {
                    Notify(core, "\uE896",
                        L.T($"Spotright v{manifest.Version} Available", $"发现新版本 Spotright v{manifest.Version}"),
                        L.T("Run Check for Updates or use the tray menu to update", "运行“检查更新”或从托盘一键更新"),
                        isError: false);
                }
            }
            else
            {
                SetLatestAvailable(null);
                if (manual)
                {
                    Notify(core, "\uE73E",
                        L.T("Spotright is up to date", "Spotright 已是最新版本"),
                        $"v{current}",
                        isError: false);
                }
            }

            return new UpdateCheckOutcome(Succeeded: true, UpdateAvailable: isNewer, CurrentVersion: current, LatestRelease: manifest);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or FormatException)
        {
            Log.Write($"Update check failed: {ex.Message}");
            if (manual && !ct.IsCancellationRequested)
            {
                Notify(core, "\uE7BA", L.CheckForUpdates,
                    L.T("Could not check for updates while offline.", "当前离线或网络超时，暂时无法检查更新。"),
                    isError: true);
            }
            return new UpdateCheckOutcome(Succeeded: false, UpdateAvailable: false, CurrentVersion: current, Error: ex.Message);
        }
    }

    /// <summary>
    /// Downloads the architecture-matched Inno Setup installer and <c>SHA256SUMS.txt</c> strictly from
    /// trusted GitHub HTTPS hosts, verifies the SHA-256 hash in constant time, and verifies the
    /// Authenticode signature against <see cref="UpdateInstallerPolicy"/>.
    /// </summary>
    public static async Task<VerifiedUpdatePackage> DownloadAndVerifyInstallerAsync(
        UpdateReleaseManifest manifest,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        var installer = manifest.InstallerAsset
            ?? throw new InvalidOperationException(L.T(
                $"Release v{manifest.Version} does not contain a {manifest.ArchitectureRid} Windows installer.",
                $"版本 v{manifest.Version} 未包含适用于 {manifest.ArchitectureRid} 的 Windows 安装包。"));

        var checksums = manifest.ChecksumsAsset
            ?? throw new InvalidOperationException(L.T(
                "Release is missing SHA256SUMS.txt; refusing silent install for security.",
                "该版本缺少 SHA256SUMS.txt 校验文件，为保障安全已拒绝静默安装。"));

        if (!UpdateInstallerPolicy.IsTrustedDownloadUrl(installer.DownloadUrl)
            || !UpdateInstallerPolicy.IsTrustedDownloadUrl(checksums.DownloadUrl))
        {
            throw new InvalidOperationException(L.T(
                "Update download URL failed HTTPS host trust policy.",
                "更新下载地址未通过 HTTPS 可信域名校验。"));
        }

        if (installer.SizeBytes > UpdateInstallerPolicy.MaxInstallerSizeBytes)
        {
            throw new InvalidOperationException(L.T(
                "Installer exceeds maximum allowed size limit (256 MB).",
                "安装包体积超出安全上限（256 MB）。"));
        }

        // 1. Download SHA256SUMS.txt
        progress?.Report(new UpdateDownloadProgress(
            UpdateDownloadStage.FetchingChecksums, 0, 0,
            L.T("Downloading SHA-256 checksums…", "正在下载 SHA-256 校验文件…")));

        string sumsContent;
        using (var sumsResp = await SendTrustedGetAsync(checksums.DownloadUrl, ct).ConfigureAwait(false))
        {
            var sumsBytes = await ReadBoundedBytesAsync(sumsResp, UpdateInstallerPolicy.MaxChecksumsSizeBytes, ct).ConfigureAwait(false);
            sumsContent = System.Text.Encoding.UTF8.GetString(sumsBytes);
        }

        if (!Sha256SumsParser.TryFindHash(sumsContent, installer.Name, out var expectedHash))
        {
            throw new InvalidOperationException(L.T(
                $"SHA256SUMS.txt does not list a checksum for {installer.Name}.",
                $"SHA256SUMS.txt 中未找到 {installer.Name} 对应的校验值。"));
        }

        // 2. Stage directory & reuse verified file if already present
        var stageDir = Path.Combine(AppPaths.UpdatesDir, UpdateInstallerPolicy.SanitizeVersionFolder(manifest.Version));
        Directory.CreateDirectory(stageDir);

        var safeFileName = Path.GetFileName(installer.Name);
        var finalPath = Path.Combine(stageDir, safeFileName);
        var partPath = finalPath + ".part";

        if (File.Exists(finalPath))
        {
            var reused = TryValidateExistingFile(manifest, finalPath, expectedHash);
            if (reused is not null)
            {
                progress?.Report(new UpdateDownloadProgress(
                    UpdateDownloadStage.Ready,
                    installer.SizeBytes,
                    installer.SizeBytes,
                    L.T("Verified cached update package.", "已复用并校验本地更新包。")));
                return reused;
            }
            TryDeleteFile(finalPath);
        }

        // 3. Stream-download installer to .part file
        TryDeleteFile(partPath);
        try
        {
            using (var resp = await SendTrustedGetAsync(installer.DownloadUrl, ct).ConfigureAwait(false))
            {
                var totalBytes = resp.Content.Headers.ContentLength ?? installer.SizeBytes;
                if (totalBytes > UpdateInstallerPolicy.MaxInstallerSizeBytes)
                {
                    throw new InvalidOperationException(L.T(
                        "Installer exceeds maximum allowed size limit (256 MB).",
                        "安装包体积超出安全上限（256 MB）。"));
                }

                await using var netStream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var fileStream = new FileStream(
                    partPath,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 64 * 1024,
                    useAsync: true);

                var buffer = new byte[64 * 1024];
                long received = 0;
                var lastReportTick = Environment.TickCount64;

                progress?.Report(new UpdateDownloadProgress(
                    UpdateDownloadStage.DownloadingInstaller, 0, totalBytes,
                    FormatDownloadStatus(0, totalBytes)));

                while (true)
                {
                    var read = await netStream.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
                    if (read == 0) break;

                    received += read;
                    if (received > UpdateInstallerPolicy.MaxInstallerSizeBytes)
                    {
                        throw new InvalidOperationException(L.T(
                            "Installer download exceeded maximum allowed size limit (256 MB).",
                            "安装包下载体积超出安全上限（256 MB）。"));
                    }

                    await fileStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);

                    var nowTick = Environment.TickCount64;
                    if (nowTick - lastReportTick >= 80 || (totalBytes > 0 && received >= totalBytes))
                    {
                        lastReportTick = nowTick;
                        progress?.Report(new UpdateDownloadProgress(
                            UpdateDownloadStage.DownloadingInstaller,
                            received,
                            totalBytes,
                            FormatDownloadStatus(received, totalBytes)));
                    }
                }

                await fileStream.FlushAsync(ct).ConfigureAwait(false);
            }

            // 4. Constant-time SHA-256 verification
            progress?.Report(new UpdateDownloadProgress(
                UpdateDownloadStage.VerifyingChecksum, installer.SizeBytes, installer.SizeBytes,
                L.T("Verifying SHA-256 integrity…", "正在校验 SHA-256 文件完整性…")));

            await using (var verifyStream = new FileStream(partPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (!Sha256SumsParser.VerifySha256(verifyStream, expectedHash))
                {
                    throw new InvalidOperationException(L.T(
                        "SHA-256 checksum mismatch! The downloaded installer may be corrupted or tampered with.",
                        "SHA-256 校验失败！下载的安装包可能已损坏或被篡改，已自动删除。"));
                }
            }

            // 5. Authenticode signature anti-downgrade check
            progress?.Report(new UpdateDownloadProgress(
                UpdateDownloadStage.VerifyingSignature, installer.SizeBytes, installer.SizeBytes,
                L.T("Verifying digital signature…", "正在验证 Authenticode 数字签名…")));

            var currentExe = Environment.ProcessPath;
            var currentSig = AuthenticodeVerifier.VerifyFile(currentExe);
            var downloadedSig = AuthenticodeVerifier.VerifyFile(partPath);
            var trust = UpdateInstallerPolicy.EvaluateSignatureTrust(
                currentAppSigned: currentSig.IsSigned && currentSig.IsValid,
                currentPublisherCn: currentSig.PublisherCn,
                downloadedSigned: downloadedSig.IsSigned,
                downloadedValid: downloadedSig.IsValid,
                downloadedPublisherCn: downloadedSig.PublisherCn);

            if (!trust.Allowed)
            {
                throw new InvalidOperationException(trust.Reason);
            }

            // 6. Atomically promote .part -> final .exe
            File.Move(partPath, finalPath, overwrite: true);

            progress?.Report(new UpdateDownloadProgress(
                UpdateDownloadStage.Ready, installer.SizeBytes, installer.SizeBytes,
                L.T("Update verified and ready to install.", "更新包校验通过，准备安装。")));

            return new VerifiedUpdatePackage(manifest, finalPath, expectedHash, downloadedSig, trust);
        }
        catch
        {
            TryDeleteFile(partPath);
            throw;
        }
    }

    /// <summary>
    /// Launches the verified Inno Setup installer silently with <c>/SPOTRIGHT_UPDATE</c> so Inno Setup
    /// replaces Spotright in-place and immediately relaunches the new version with <c>--updated</c>,
    /// then exits the current Spotright process cleanly to release its mutex and locked binaries.
    /// </summary>
    public static void LaunchSilentInstallAndRestart(AppCore core, VerifiedUpdatePackage package)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(package);

        if (!File.Exists(package.InstallerPath))
        {
            throw new FileNotFoundException("Verified installer file was not found.", package.InstallerPath);
        }

        var installMode = AuthenticodeVerifier.DetectCurrentInstallMode();
        var targetDir = installMode == UpdateInstallMode.Portable ? null : AppContext.BaseDirectory;
        var effectiveMode = installMode == UpdateInstallMode.Portable ? UpdateInstallMode.PerUserInstaller : installMode;
        var args = UpdateInstallerPolicy.BuildSilentInstallArguments(effectiveMode, targetDir);

        Log.Write($"Launching silent update installer: \"{package.InstallerPath}\" {args} ({package.TrustDecision.Reason})");

        var startInfo = new ProcessStartInfo
        {
            FileName = package.InstallerPath,
            Arguments = args,
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(package.InstallerPath) ?? AppPaths.UpdatesDir,
        };

        var proc = Process.Start(startInfo)
            ?? throw new InvalidOperationException(L.T("Failed to launch Spotright installer.", "无法启动 Spotright 安装程序。"));
        _ = proc;

        // Exit immediately on the UI thread so Local\Spotright.Instance mutex and DLL locks release cleanly.
        Dispatcher.UIThread.Post(() => core.Quit());
    }

    private static VerifiedUpdatePackage? TryValidateExistingFile(
        UpdateReleaseManifest manifest,
        string path,
        string expectedHash)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!Sha256SumsParser.VerifySha256(fs, expectedHash)) return null;

            var currentSig = AuthenticodeVerifier.VerifyFile(Environment.ProcessPath);
            var downloadedSig = AuthenticodeVerifier.VerifyFile(path);
            var trust = UpdateInstallerPolicy.EvaluateSignatureTrust(
                currentAppSigned: currentSig.IsSigned && currentSig.IsValid,
                currentPublisherCn: currentSig.PublisherCn,
                downloadedSigned: downloadedSig.IsSigned,
                downloadedValid: downloadedSig.IsValid,
                downloadedPublisherCn: downloadedSig.PublisherCn);

            return trust.Allowed
                ? new VerifiedUpdatePackage(manifest, path, expectedHash, downloadedSig, trust)
                : null;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<HttpResponseMessage> SendTrustedGetAsync(string initialUrl, CancellationToken ct)
    {
        var currentUrl = initialUrl;
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            if (!UpdateInstallerPolicy.IsTrustedDownloadUrl(currentUrl))
            {
                throw new InvalidOperationException(L.T(
                    $"Blocked untrusted redirect target: {currentUrl}",
                    $"已拦截不可信的重定向地址：{currentUrl}"));
            }

            using var req = new HttpRequestMessage(HttpMethod.Get, currentUrl);
            req.Headers.UserAgent.ParseAdd("Spotright");

            var resp = await DownloadHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (IsRedirect(resp.StatusCode) && resp.Headers.Location is { } loc)
            {
                var nextUri = loc.IsAbsoluteUri ? loc : new Uri(new Uri(currentUrl), loc);
                resp.Dispose();
                currentUrl = nextUri.AbsoluteUri;
                continue;
            }

            if (!resp.IsSuccessStatusCode)
            {
                var code = (int)resp.StatusCode;
                resp.Dispose();
                throw new HttpRequestException($"HTTP {code} downloading update asset.");
            }

            return resp;
        }

        throw new InvalidOperationException(L.T("Too many redirects while downloading update.", "下载更新时重定向次数过多。"));
    }

    private static bool IsRedirect(HttpStatusCode code) =>
        code is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static async Task<byte[]> ReadBoundedBytesAsync(HttpResponseMessage response, long maxBytes, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength is { } len && len > maxBytes)
        {
            throw new InvalidOperationException("Checksums file exceeds maximum size.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buf = new byte[8192];
        while (true)
        {
            var read = await stream.ReadAsync(buf.AsMemory(), ct).ConfigureAwait(false);
            if (read == 0) break;
            if (ms.Length + read > maxBytes)
            {
                throw new InvalidOperationException("Checksums file exceeds maximum size.");
            }
            ms.Write(buf, 0, read);
        }
        return ms.ToArray();
    }

    private static string FormatDownloadStatus(long received, long total)
    {
        var recMb = received / (1024.0 * 1024.0);
        if (total > 0)
        {
            var totMb = total / (1024.0 * 1024.0);
            var pct = Math.Clamp((int)Math.Round(received * 100.0 / total), 0, 100);
            return L.T(
                $"Downloading installer… {recMb:0.1} / {totMb:0.1} MB ({pct}%)",
                $"正在下载安装包… {recMb:0.1} / {totMb:0.1} MB（{pct}%）");
        }
        return L.T($"Downloading installer… {recMb:0.1} MB", $"正在下载安装包… {recMb:0.1} MB");
    }

    private static void SetLatestAvailable(UpdateReleaseManifest? manifest)
    {
        _latestAvailable = manifest;
        UpdateAvailableChanged?.Invoke(manifest);
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { /* ignored */ }
    }

    private static HttpClient CreateApiHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Spotright");
        return client;
    }

    private static HttpClient CreateDownloadHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Spotright");
        return client;
    }

    private static void Notify(AppCore core, string glyph, string title, string? subtitle, bool isError)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (core.ShowHud is { } hud)
            {
                hud(glyph, title, subtitle);
            }
            else if (core.Palette is not null)
            {
                var line = string.IsNullOrWhiteSpace(subtitle) ? title : $"{title} — {subtitle}";
                core.Palette.ShowNotice(line, isError);
            }
        });
    }
}
