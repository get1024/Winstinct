using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Threading;
using Spotright.Core.CloudSync;
using Spotright.Core.Launcher;
using Spotright.Core.Quicklinks;
using Spotright.Core.Settings;
using Spotright.Core.Widgets;
using Spotright.Core.WindowManagement;
using Spotright.Features.Notes;
using Spotright.Features.Snippets;
using Spotright.Features.Updates;
using Spotright.Services;

namespace Spotright.Features.CloudSync;

/// <summary>Outcome of one end-to-end encrypted Cloud Sync reconciliation cycle.</summary>
public sealed record CloudSyncResult(
    bool Succeeded,
    int Pushed,
    int Pulled,
    int ConflictsResolved,
    string? Error = null);

/// <summary>
/// End-to-end encrypted Cloud Sync coordinator for Spotright.
/// Encrypts every enabled category payload with <see cref="SyncCryptoEnvelope.Encrypt"/> using the DPAPI-stored
/// passphrase (<c>cloudsync:passphrase</c>) and <see cref="SyncRecord.BuildAssociatedData"/>, supports both
/// <see cref="SyncTransportKind.Folder"/> (<c>.spsync</c> files for OneDrive/Dropbox/iCloud/Syncthing) and
/// <see cref="SyncTransportKind.WebDav"/> (<c>GET</c>/<c>PUT</c> with Basic auth), reconciles deterministically
/// via <see cref="SyncLedger.Reconcile"/>, merges settings via <see cref="SyncSettingScope.MergeSyncedSettings"/>,
/// updates <see cref="AppCore.SyncState"/>, hot-reloads affected stores, and drives periodic background sync.
/// </summary>
public sealed class CloudSyncService : IDisposable
{
    public const string PassphraseVaultKey = "cloudsync:passphrase";
    public const string WebDavPasswordVaultKey = "cloudsync:webdavPassword";

    private const string VaultIndexFileName = "vault-index.json";
    private const string RecordFileExtension = ".spsync";
    private const SyncCategory SupportedCategories = SyncCategory.DefaultSafe;

    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(25);
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions WireJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private static readonly JsonSerializerOptions StoreJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private sealed class EncryptedRecordEnvelope
    {
        public int Version { get; set; } = 1;
        public string Key { get; set; } = string.Empty;
        public SyncCategory Category { get; set; }
        public long Revision { get; set; }
        public DateTimeOffset ModifiedUtc { get; set; }
        public string DeviceId { get; set; } = string.Empty;
        public bool IsDeleted { get; set; }
        public string ContentSha256 { get; set; } = string.Empty;
        public string EnvelopeBase64 { get; set; } = string.Empty;
    }

    private sealed class VaultIndexDocument
    {
        public int Version { get; set; } = 1;
        public DateTimeOffset UpdatedUtc { get; set; }
        public List<string> RecordFiles { get; set; } = [];
        public List<SyncDeviceInfo> Devices { get; set; } = [];
    }

    private sealed class CustomizationDocument
    {
        public Dictionary<string, string>? Aliases { get; set; }
        public List<string>? HiddenEntries { get; set; }
        public Dictionary<string, string>? EntryHotkeys { get; set; }
    }

    private sealed class WidgetsDocument
    {
        public int Version { get; set; } = 1;
        public List<WidgetSlot>? Slots { get; set; }
    }

    private sealed class QuicklinksDocument
    {
        public int Version { get; set; } = 1;
        public List<QuicklinkEntry>? Quicklinks { get; set; }
    }

    private readonly AppCore _core;
    private readonly SemaphoreSlim _syncGate = new(1, 1);
    private readonly Lock _timerGate = new();
    private readonly HttpClient _http;

    private CancellationTokenSource? _backgroundCts;
    private bool _disposed;

    public CloudSyncService(AppCore core)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Spotright");

        _core.SettingsChanged += OnSettingsChanged;
        RestartBackgroundTimer(initialDelay: true);
    }

    /// <summary>Executes one E2EE Cloud Sync reconciliation cycle against the configured Folder or WebDAV transport.</summary>
    public async Task<CloudSyncResult> SyncAsync(bool manual, CancellationToken ct = default)
    {
        if (_disposed)
        {
            return new CloudSyncResult(false, 0, 0, 0, "Cloud Sync service is disposed.");
        }

        if (!await _syncGate.WaitAsync(manual ? TimeSpan.FromSeconds(2) : TimeSpan.Zero, ct).ConfigureAwait(false))
        {
            if (manual)
            {
                Notify("\uE895", L.SyncNow, L.T("A sync cycle is already in progress.", "同步正在进行中。"), isError: false);
            }
            return new CloudSyncResult(false, 0, 0, 0, "Sync already in progress.");
        }

        try
        {
            var cfg = _core.Settings.CloudSync.Clone();
            if (!cfg.Enabled || cfg.Transport == SyncTransportKind.Disabled)
            {
                const string msg = "Cloud Sync is disabled.";
                if (manual)
                {
                    Notify("\uE753", L.SyncNow,
                        L.T("Enable Cloud Sync in Settings → Cloud Sync.", "请在“设置 → 云同步”中启用并配置同步。"),
                        isError: false);
                }
                return new CloudSyncResult(false, 0, 0, 0, msg);
            }

            var passphrase = SecretVault.Get(PassphraseVaultKey);
            if (string.IsNullOrWhiteSpace(passphrase))
            {
                const string msg = "Missing E2EE sync passphrase.";
                if (manual)
                {
                    Notify("\uE72E", L.SyncNow,
                        L.T("Set your E2EE encryption passphrase in Settings → Cloud Sync.", "请先在“设置 → 云同步”中设置端到端加密口令。"),
                        isError: true);
                }
                return new CloudSyncResult(false, 0, 0, 0, msg);
            }

            if (cfg.Transport == SyncTransportKind.Folder && string.IsNullOrWhiteSpace(cfg.SyncFolderPath))
            {
                const string msg = "Sync folder path is not configured.";
                if (manual)
                {
                    Notify("\uE7BA", L.SyncNow,
                        L.T("Choose a sync folder in Settings → Cloud Sync.", "请先在“设置 → 云同步”中选择同步文件夹。"),
                        isError: true);
                }
                return new CloudSyncResult(false, 0, 0, 0, msg);
            }

            if (cfg.Transport == SyncTransportKind.WebDav && !TryNormalizeWebDavBaseUri(cfg.WebDavUrl, out _))
            {
                const string msg = "WebDAV URL is missing or invalid.";
                if (manual)
                {
                    Notify("\uE7BA", L.SyncNow,
                        L.T("Enter a valid http(s) WebDAV URL in Settings → Cloud Sync.", "请先在“设置 → 云同步”中填写有效的 WebDAV 地址。"),
                        isError: true);
                }
                return new CloudSyncResult(false, 0, 0, 0, msg);
            }

            var enabledCategories = cfg.Categories & SupportedCategories;
            if (enabledCategories == SyncCategory.None)
            {
                const string msg = "No sync categories selected.";
                if (manual)
                {
                    Notify("\uE7BA", L.SyncNow,
                        L.T("Select at least one data category in Settings → Cloud Sync.", "请至少选择一个要同步的数据类别。"),
                        isError: false);
                }
                return new CloudSyncResult(false, 0, 0, 0, msg);
            }

            var nowUtc = DateTimeOffset.UtcNow;
            var deviceId = _core.SyncState.DeviceId;
            var localDevice = new SyncDeviceInfo(
                DeviceId: deviceId,
                MachineName: Environment.MachineName,
                LastSeenUtc: nowUtc,
                AppVersion: UpdateService.GetCurrentVersion().ToString());

            // 1. Gather local category payloads & tombstones.
            var localRecords = GatherLocalRecords(enabledCategories, deviceId, nowUtc);

            // 2. Fetch remote encrypted envelopes & vault index from Folder or WebDAV.
            var (remoteEnvelopes, remoteIndex) = cfg.Transport == SyncTransportKind.Folder
                ? ReadRemoteFromFolder(cfg.SyncFolderPath!)
                : await ReadRemoteFromWebDavAsync(cfg, ct).ConfigureAwait(false);

            var remoteEnvelopeByKey = new Dictionary<(SyncCategory Category, string Key), EncryptedRecordEnvelope>();
            var remoteRecords = new List<SyncRecord>(remoteEnvelopes.Count);
            foreach (var env in remoteEnvelopes)
            {
                if (string.IsNullOrWhiteSpace(env.Key) || env.Category == SyncCategory.None) continue;
                var trimmedKey = env.Key.Trim();
                remoteEnvelopeByKey[(env.Category, trimmedKey)] = env;
                remoteRecords.Add(new SyncRecord(
                    Key: trimmedKey,
                    Category: env.Category,
                    Revision: env.Revision,
                    ModifiedUtc: env.ModifiedUtc.ToUniversalTime(),
                    DeviceId: env.DeviceId ?? string.Empty,
                    IsDeleted: env.IsDeleted,
                    ContentSha256: env.ContentSha256 ?? string.Empty,
                    Payload: null));
            }

            // 3. Reconcile deterministically via Last-Write-Wins SyncLedger.
            var plan = SyncLedger.Reconcile(localRecords, remoteRecords, enabledCategories);

            // 4. Decrypt ALL pulled records before touching any local file (fail-closed on wrong passphrase / tampering).
            var decryptedPulls = new List<(SyncRecord Record, byte[] Plaintext)>(plan.ToPull.Count);
            foreach (var pullRec in plan.ToPull)
            {
                if (!remoteEnvelopeByKey.TryGetValue((pullRec.Category, pullRec.Key), out var env)
                    || string.IsNullOrWhiteSpace(env.EnvelopeBase64))
                {
                    continue;
                }

                var cipherBytes = Convert.FromBase64String(env.EnvelopeBase64);
                var aad = SyncRecord.BuildAssociatedData(pullRec.Key, pullRec.Category);
                var plaintext = SyncCryptoEnvelope.Decrypt(cipherBytes, passphrase, aad);

                if (!pullRec.IsDeleted && !string.IsNullOrWhiteSpace(pullRec.ContentSha256))
                {
                    var actualSha = SyncRecord.ComputeContentSha256(plaintext);
                    if (!string.Equals(actualSha, pullRec.ContentSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new CryptographicException($"Content SHA-256 mismatch for '{pullRec.Key}'.");
                    }
                }

                decryptedPulls.Add((pullRec, plaintext));
            }

            // 5. Apply pulled changes & hot-reload affected Spotright stores cleanly.
            var appliedPulls = new List<SyncRecord>(decryptedPulls.Count);
            var touchedCategories = SyncCategory.None;
            foreach (var (rec, plaintext) in decryptedPulls)
            {
                ApplyPulledRecord(rec, plaintext);
                touchedCategories |= rec.Category;
                appliedPulls.Add(rec);
            }

            if (touchedCategories != SyncCategory.None)
            {
                await ReloadAffectedStoresAsync(touchedCategories).ConfigureAwait(false);
            }

            // 6. Encrypt & push outgoing records with per-record PBKDF2 + AES-256-GCM AEAD.
            var pushedFileNames = new List<string>(plan.ToPush.Count);
            foreach (var pushRec in plan.ToPush)
            {
                var payloadBytes = pushRec.IsDeleted ? Array.Empty<byte>() : (pushRec.Payload ?? Array.Empty<byte>());
                var aad = SyncRecord.BuildAssociatedData(pushRec.Key, pushRec.Category);
                var encrypted = SyncCryptoEnvelope.Encrypt(payloadBytes, passphrase, aad);

                var envelope = new EncryptedRecordEnvelope
                {
                    Version = 1,
                    Key = pushRec.Key,
                    Category = pushRec.Category,
                    Revision = pushRec.Revision,
                    ModifiedUtc = pushRec.ModifiedUtc.ToUniversalTime(),
                    DeviceId = pushRec.DeviceId,
                    IsDeleted = pushRec.IsDeleted,
                    ContentSha256 = pushRec.ContentSha256,
                    EnvelopeBase64 = Convert.ToBase64String(encrypted),
                };

                var fileName = BuildRecordFileName(pushRec.Category, pushRec.Key);
                var serialized = JsonSerializer.Serialize(envelope, WireJsonOptions);

                if (cfg.Transport == SyncTransportKind.Folder)
                {
                    WriteFolderFileAtomically(cfg.SyncFolderPath!, fileName, serialized);
                }
                else
                {
                    await PutWebDavTextAsync(cfg, fileName, serialized, ct).ConfigureAwait(false);
                }

                pushedFileNames.Add(fileName);
            }

            // 7. Update vault-index.json (file manifest + peer device presence) and SyncStateStore.
            var nextIndex = BuildMergedVaultIndex(remoteIndex, remoteEnvelopes, pushedFileNames, localDevice, nowUtc);
            var indexJson = JsonSerializer.Serialize(nextIndex, WireJsonOptions);
            if (cfg.Transport == SyncTransportKind.Folder)
            {
                WriteFolderFileAtomically(cfg.SyncFolderPath!, VaultIndexFileName, indexJson);
            }
            else
            {
                await PutWebDavTextAsync(cfg, VaultIndexFileName, indexJson, ct).ConfigureAwait(false);
            }

            foreach (var peer in nextIndex.Devices)
            {
                if (!string.IsNullOrWhiteSpace(peer.DeviceId)
                    && !string.Equals(peer.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                {
                    _core.SyncState.UpsertDevice(peer);
                }
            }

            var syncedRecords = new List<SyncRecord>(plan.ToPush.Count + appliedPulls.Count);
            syncedRecords.AddRange(plan.ToPush);
            syncedRecords.AddRange(appliedPulls);
            _core.SyncState.RecordSyncCompleted(nowUtc, syncedRecords, localDevice);

            // 8. Surface crisp Liquid Glass HUD feedback.
            if (manual || appliedPulls.Count > 0)
            {
                if (plan.ToPush.Count > 0 || appliedPulls.Count > 0)
                {
                    var subtitle = L.T(
                        $"↑ {plan.ToPush.Count} pushed · ↓ {appliedPulls.Count} pulled",
                        $"↑ 上传 {plan.ToPush.Count} 项 · ↓ 拉取 {appliedPulls.Count} 项");
                    Notify("\uE895", L.T("Cloud Sync Complete", "云同步完成"), subtitle, isError: false);
                }
                else if (manual)
                {
                    Notify("\uE73E", L.T("Cloud Sync Up to Date", "云同步已是最新"),
                        L.T("All encrypted categories are in sync.", "所有端到端加密类别均已同步。"),
                        isError: false);
                }
            }

            return new CloudSyncResult(
                Succeeded: true,
                Pushed: plan.ToPush.Count,
                Pulled: appliedPulls.Count,
                ConflictsResolved: plan.ResolvedConflicts.Count);
        }
        catch (CryptographicException ex)
        {
            Log.Write($"cloudsync decryption failed: {ex.Message}");
            Notify("\uE72E", L.T("Cloud Sync Decryption Failed", "云同步解密失败"),
                L.T("Wrong passphrase or tampered vault record.", "加密口令不匹配或同步数据已损坏。"),
                isError: true);
            return new CloudSyncResult(false, 0, 0, 0, ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Write($"cloudsync failed: {ex.Message}");
            if (manual)
            {
                Notify("\uE7BA", L.T("Cloud Sync Failed", "云同步失败"), ex.Message, isError: true);
            }
            return new CloudSyncResult(false, 0, 0, 0, ex.Message);
        }
        finally
        {
            _syncGate.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _core.SettingsChanged -= OnSettingsChanged;
        StopBackgroundTimer();
        try { _http.Dispose(); } catch { /* shutting down */ }
        try { _syncGate.Dispose(); } catch { /* shutting down */ }
    }

    // MARK: - Background Periodic Timer

    private void OnSettingsChanged(SettingsDiff diff)
    {
        if (_disposed || !diff.Affects(SettingsSection.CloudSync)) return;
        RestartBackgroundTimer(initialDelay: false);
    }

    private void RestartBackgroundTimer(bool initialDelay)
    {
        CancellationToken token;
        int intervalMinutes;
        bool enabled;

        lock (_timerGate)
        {
            if (_disposed) return;
            StopBackgroundTimerLocked();

            var cfg = _core.Settings.CloudSync;
            enabled = cfg.Enabled && cfg.Transport != SyncTransportKind.Disabled;
            intervalMinutes = Math.Clamp(cfg.AutoSyncIntervalMinutes, 1, 1440);
            if (!enabled) return;

            var cts = new CancellationTokenSource();
            _backgroundCts = cts;
            token = cts.Token;
        }

        _ = RunBackgroundLoopAsync(intervalMinutes, initialDelay, token);
    }

    private void StopBackgroundTimer()
    {
        lock (_timerGate)
        {
            StopBackgroundTimerLocked();
        }
    }

    private void StopBackgroundTimerLocked()
    {
        var cts = _backgroundCts;
        _backgroundCts = null;
        if (cts is null) return;
        try { cts.Cancel(); } catch { }
        try { cts.Dispose(); } catch { }
    }

    private async Task RunBackgroundLoopAsync(int intervalMinutes, bool initialDelay, CancellationToken ct)
    {
        try
        {
            if (initialDelay)
            {
                await Task.Delay(StartupDelay, ct).ConfigureAwait(false);
                if (!ct.IsCancellationRequested && IsAutoSyncReady())
                {
                    await SyncAsync(manual: false, ct).ConfigureAwait(false);
                }
            }

            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(intervalMinutes));
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (IsAutoSyncReady())
                {
                    await SyncAsync(manual: false, ct).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Clean shutdown or timer reschedule.
        }
    }

    private bool IsAutoSyncReady()
    {
        var cfg = _core.Settings.CloudSync;
        return cfg.Enabled
            && cfg.Transport != SyncTransportKind.Disabled
            && SecretVault.Has(PassphraseVaultKey);
    }

    // MARK: - Local Gathering

    private List<SyncRecord> GatherLocalRecords(SyncCategory enabled, string deviceId, DateTimeOffset nowUtc)
    {
        var records = new List<SyncRecord>();

        if (enabled.HasFlag(SyncCategory.Settings))
        {
            var rawJson = File.Exists(AppPaths.Settings)
                ? File.ReadAllText(AppPaths.Settings, Encoding.UTF8)
                : SettingsSerializer.Serialize(_core.Settings);
            var strippedJson = SyncSettingScope.StripDeviceLocalKeys(rawJson);
            var bytes = Utf8NoBom.GetBytes(strippedJson);
            var mtime = File.Exists(AppPaths.Settings)
                ? new DateTimeOffset(File.GetLastWriteTimeUtc(AppPaths.Settings), TimeSpan.Zero)
                : nowUtc;
            records.Add(BuildLocalRecord("settings.json", SyncCategory.Settings, bytes, mtime, deviceId, nowUtc));
        }

        if (enabled.HasFlag(SyncCategory.Customization))
        {
            AddSingleFileRecordIfPresent(records, "launcher-customization.json", SyncCategory.Customization, AppPaths.Customization, deviceId, nowUtc);
        }

        if (enabled.HasFlag(SyncCategory.Quicklinks))
        {
            var bytes = File.Exists(AppPaths.Quicklinks)
                ? File.ReadAllBytes(AppPaths.Quicklinks)
                : Utf8NoBom.GetBytes(_core.Quicklinks.ExportJson());
            var mtime = File.Exists(AppPaths.Quicklinks)
                ? new DateTimeOffset(File.GetLastWriteTimeUtc(AppPaths.Quicklinks), TimeSpan.Zero)
                : nowUtc;
            records.Add(BuildLocalRecord("quicklinks.json", SyncCategory.Quicklinks, bytes, mtime, deviceId, nowUtc));
        }

        if (enabled.HasFlag(SyncCategory.WindowLayouts))
        {
            var bytes = File.Exists(AppPaths.WindowLayouts)
                ? File.ReadAllBytes(AppPaths.WindowLayouts)
                : Utf8NoBom.GetBytes(_core.WindowLayouts.ExportJson());
            var mtime = File.Exists(AppPaths.WindowLayouts)
                ? new DateTimeOffset(File.GetLastWriteTimeUtc(AppPaths.WindowLayouts), TimeSpan.Zero)
                : nowUtc;
            records.Add(BuildLocalRecord("window-layouts.json", SyncCategory.WindowLayouts, bytes, mtime, deviceId, nowUtc));
        }

        if (enabled.HasFlag(SyncCategory.CustomCommands))
        {
            var bytes = File.Exists(AppPaths.CustomCommands)
                ? File.ReadAllBytes(AppPaths.CustomCommands)
                : Utf8NoBom.GetBytes(_core.CustomCommands.ExportJson());
            var mtime = File.Exists(AppPaths.CustomCommands)
                ? new DateTimeOffset(File.GetLastWriteTimeUtc(AppPaths.CustomCommands), TimeSpan.Zero)
                : nowUtc;
            records.Add(BuildLocalRecord("custom-commands.json", SyncCategory.CustomCommands, bytes, mtime, deviceId, nowUtc));
        }

        if (enabled.HasFlag(SyncCategory.Widgets))
        {
            AddSingleFileRecordIfPresent(records, "widgets.json", SyncCategory.Widgets, AppPaths.Widgets, deviceId, nowUtc);
        }

        if (enabled.HasFlag(SyncCategory.Snippets))
        {
            GatherMarkdownDirectoryRecords(records, _core.SnippetsDirectory, "snippets", SyncCategory.Snippets, deviceId, nowUtc);
        }

        if (enabled.HasFlag(SyncCategory.Notes))
        {
            GatherMarkdownDirectoryRecords(records, _core.NotesDirectory, "notes", SyncCategory.Notes, deviceId, nowUtc);
        }

        return records;
    }

    private void AddSingleFileRecordIfPresent(
        List<SyncRecord> records,
        string key,
        SyncCategory category,
        string filePath,
        string deviceId,
        DateTimeOffset nowUtc)
    {
        if (!File.Exists(filePath)) return;
        var bytes = File.ReadAllBytes(filePath);
        var mtime = new DateTimeOffset(File.GetLastWriteTimeUtc(filePath), TimeSpan.Zero);
        records.Add(BuildLocalRecord(key, category, bytes, mtime, deviceId, nowUtc));
    }

    private void GatherMarkdownDirectoryRecords(
        List<SyncRecord> records,
        string directoryPath,
        string keyPrefix,
        SyncCategory category,
        string deviceId,
        DateTimeOffset nowUtc)
    {
        var liveKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (Directory.Exists(directoryPath))
        {
            foreach (var file in Directory.EnumerateFiles(directoryPath, "*.md", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(file);
                if (string.IsNullOrWhiteSpace(name) || name.StartsWith('.')) continue;

                var key = $"{keyPrefix}/{name}";
                liveKeys.Add(key);
                var bytes = File.ReadAllBytes(file);
                var mtime = new DateTimeOffset(File.GetLastWriteTimeUtc(file), TimeSpan.Zero);
                records.Add(BuildLocalRecord(key, category, bytes, mtime, deviceId, nowUtc));
            }
        }

        // Propagate deletions as tombstones for previously synced markdown files that were removed locally.
        foreach (var prev in _core.SyncState.SyncedKeys)
        {
            if (prev.Category != category) continue;
            if (liveKeys.Contains(prev.Key)) continue;

            if (prev.IsDeleted)
            {
                records.Add(new SyncRecord(
                    Key: prev.Key,
                    Category: category,
                    Revision: prev.LastSyncedRevision,
                    ModifiedUtc: prev.ModifiedUtc,
                    DeviceId: deviceId,
                    IsDeleted: true,
                    ContentSha256: string.Empty,
                    Payload: null));
            }
            else
            {
                records.Add(new SyncRecord(
                    Key: prev.Key,
                    Category: category,
                    Revision: prev.LastSyncedRevision + 1,
                    ModifiedUtc: nowUtc > prev.ModifiedUtc ? nowUtc : prev.ModifiedUtc.AddTicks(1),
                    DeviceId: deviceId,
                    IsDeleted: true,
                    ContentSha256: string.Empty,
                    Payload: null));
            }
        }
    }

    private SyncRecord BuildLocalRecord(
        string key,
        SyncCategory category,
        byte[] payload,
        DateTimeOffset fileModifiedUtc,
        string deviceId,
        DateTimeOffset nowUtc)
    {
        var sha = SyncRecord.ComputeContentSha256(payload);
        var prev = _core.SyncState.FindKeyState(key, category);

        if (prev is not null
            && !prev.IsDeleted
            && string.Equals(prev.ContentSha256, sha, StringComparison.OrdinalIgnoreCase))
        {
            return new SyncRecord(
                Key: key,
                Category: category,
                Revision: prev.LastSyncedRevision,
                ModifiedUtc: prev.ModifiedUtc,
                DeviceId: deviceId,
                IsDeleted: false,
                ContentSha256: sha,
                Payload: payload);
        }

        var nextRevision = (prev?.LastSyncedRevision ?? 0) + 1;
        var modified = fileModifiedUtc.ToUniversalTime();
        if (prev is not null && modified <= prev.ModifiedUtc)
        {
            modified = nowUtc > prev.ModifiedUtc ? nowUtc : prev.ModifiedUtc.AddMilliseconds(1);
        }

        return new SyncRecord(
            Key: key,
            Category: category,
            Revision: nextRevision,
            ModifiedUtc: modified,
            DeviceId: deviceId,
            IsDeleted: false,
            ContentSha256: sha,
            Payload: payload);
    }

    // MARK: - Applying Pulled Records & Store Hot-Reload

    private void ApplyPulledRecord(SyncRecord record, byte[] plaintext)
    {
        switch (record.Category)
        {
            case SyncCategory.Settings:
            {
                if (record.IsDeleted) return;
                var remoteSyncedJson = Encoding.UTF8.GetString(plaintext);
                var localJson = File.Exists(AppPaths.Settings)
                    ? File.ReadAllText(AppPaths.Settings, Encoding.UTF8)
                    : SettingsSerializer.Serialize(_core.Settings);
                var merged = SyncSettingScope.MergeSyncedSettings(localJson, remoteSyncedJson);
                AtomicFile.WriteAllText(AppPaths.Settings, merged);
                break;
            }

            case SyncCategory.Customization:
            {
                if (record.IsDeleted) return;
                var json = Encoding.UTF8.GetString(plaintext);
                var parsed = JsonSerializer.Deserialize<CustomizationDocument>(json, StoreJsonOptions);
                if (parsed is null) return;
                ApplyCustomizationInPlace(parsed);
                break;
            }

            case SyncCategory.Quicklinks:
            {
                if (record.IsDeleted) return;
                var json = Encoding.UTF8.GetString(plaintext);
                var parsed = JsonSerializer.Deserialize<QuicklinksDocument>(json, StoreJsonOptions);
                if (parsed?.Quicklinks is null) return;
                ApplyQuicklinksInPlace(parsed.Quicklinks);
                break;
            }

            case SyncCategory.WindowLayouts:
            {
                if (record.IsDeleted) return;
                var json = Encoding.UTF8.GetString(plaintext);
                var parsed = JsonSerializer.Deserialize<WindowLayoutStoreDocument>(json, StoreJsonOptions);
                if (parsed is null) return;
                ApplyWindowLayoutsInPlace(parsed);
                break;
            }

            case SyncCategory.CustomCommands:
            {
                if (record.IsDeleted) return;
                var json = Encoding.UTF8.GetString(plaintext);
                AtomicFile.WriteAllText(AppPaths.CustomCommands, json);
                break;
            }

            case SyncCategory.Widgets:
            {
                if (record.IsDeleted) return;
                var json = Encoding.UTF8.GetString(plaintext);
                var parsed = JsonSerializer.Deserialize<WidgetsDocument>(json, StoreJsonOptions);
                if (parsed?.Slots is { Count: > 0 } slots)
                {
                    var valid = WidgetLayoutEngine.Validate(slots) ? slots : WidgetLayoutEngine.Rebalance(slots);
                    if (valid.Count > 0)
                    {
                        _core.WidgetLayouts.SetSlots(valid);
                    }
                }
                break;
            }

            case SyncCategory.Snippets:
                ApplyMarkdownDirectoryRecord(_core.SnippetsDirectory, "snippets/", record, plaintext);
                break;

            case SyncCategory.Notes:
                ApplyMarkdownDirectoryRecord(_core.NotesDirectory, "notes/", record, plaintext);
                break;
        }
    }

    private void ApplyCustomizationInPlace(CustomizationDocument doc)
    {
        _core.Customization.ResetAll();
        if (doc.Aliases is not null)
        {
            foreach (var (k, v) in doc.Aliases) _core.Customization.SetAlias(k, v);
        }
        if (doc.HiddenEntries is not null)
        {
            foreach (var id in doc.HiddenEntries) _core.Customization.SetHidden(id, true);
        }
        if (doc.EntryHotkeys is not null)
        {
            foreach (var (k, v) in doc.EntryHotkeys) _core.Customization.SetHotkey(k, v);
        }
    }

    private void ApplyQuicklinksInPlace(IReadOnlyList<QuicklinkEntry> incoming)
    {
        if (!_core.Quicklinks.IsAvailable) return;
        var incomingById = new Dictionary<string, QuicklinkEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in incoming)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Id) || string.IsNullOrWhiteSpace(entry.Name) || string.IsNullOrWhiteSpace(entry.Link))
                continue;
            incomingById[entry.Id.Trim()] = entry;
        }

        var existingIds = _core.Quicklinks.All.Select(e => e.Id).ToList();
        foreach (var id in existingIds)
        {
            if (!incomingById.ContainsKey(id))
            {
                _core.Quicklinks.Delete(id);
            }
        }

        foreach (var entry in incomingById.Values)
        {
            if (_core.Quicklinks.Find(entry.Id) is not null)
            {
                _core.Quicklinks.Update(entry);
            }
            else
            {
                _core.Quicklinks.Add(entry);
            }
        }
    }

    private void ApplyWindowLayoutsInPlace(WindowLayoutStoreDocument doc)
    {
        if (!_core.WindowLayouts.IsAvailable) return;

        var incomingSizes = (doc.CustomSizes ?? []).Where(s => s is not null && !string.IsNullOrWhiteSpace(s.Name)).ToList();
        var incomingSizeIds = new HashSet<string>(incomingSizes.Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
        foreach (var existing in _core.WindowLayouts.CustomSizes.ToList())
        {
            if (!incomingSizeIds.Contains(existing.Id)) _core.WindowLayouts.DeleteCustomSize(existing.Id);
        }
        foreach (var size in incomingSizes) _core.WindowLayouts.SaveCustomSize(size);

        var incomingLayouts = (doc.Layouts ?? []).Where(l => l is not null && !string.IsNullOrWhiteSpace(l.Name)).ToList();
        var incomingLayoutIds = new HashSet<string>(incomingLayouts.Select(l => l.Id), StringComparer.OrdinalIgnoreCase);
        foreach (var existing in _core.WindowLayouts.Layouts.ToList())
        {
            if (!incomingLayoutIds.Contains(existing.Id)) _core.WindowLayouts.DeleteLayout(existing.Id);
        }
        foreach (var layout in incomingLayouts) _core.WindowLayouts.SaveLayout(layout);

        var incomingRooms = (doc.Rooms ?? []).Where(r => r is not null && !string.IsNullOrWhiteSpace(r.Name)).ToList();
        var incomingRoomIds = new HashSet<string>(incomingRooms.Select(r => r.Id), StringComparer.OrdinalIgnoreCase);
        foreach (var existing in _core.WindowLayouts.Rooms.ToList())
        {
            if (!incomingRoomIds.Contains(existing.Id)) _core.WindowLayouts.DeleteRoom(existing.Id);
        }
        foreach (var room in incomingRooms) _core.WindowLayouts.SaveRoom(room);
    }

    private static void ApplyMarkdownDirectoryRecord(string directoryPath, string prefix, SyncRecord record, byte[] plaintext)
    {
        var relativeName = record.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? record.Key[prefix.Length..]
            : record.Key;

        if (!TryResolveConfinedMarkdownPath(directoryPath, relativeName, out var fullPath))
        {
            Log.Write($"cloudsync skipped unsafe markdown sync key '{record.Key}'.");
            return;
        }

        if (record.IsDeleted)
        {
            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
            }
            return;
        }

        Directory.CreateDirectory(directoryPath);
        WriteBytesAtomically(fullPath, plaintext);
        try
        {
            File.SetLastWriteTimeUtc(fullPath, record.ModifiedUtc.UtcDateTime);
        }
        catch
        {
            // Best-effort timestamp alignment.
        }
    }

    private async Task ReloadAffectedStoresAsync(SyncCategory touched)
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (touched.HasFlag(SyncCategory.Settings))
            {
                _core.ReloadSettingsFromDisk();
            }

            if (touched.HasFlag(SyncCategory.CustomCommands))
            {
                _core.CustomCommands.Load();
            }

            if (touched.HasFlag(SyncCategory.Snippets))
            {
                SnippetsFeature.NotifySnippetsChanged(_core);
            }

            if (touched.HasFlag(SyncCategory.Notes))
            {
                NotesFeature.NotifyNotesChanged(_core);
            }

            if (touched.HasFlag(SyncCategory.Customization) || touched.HasFlag(SyncCategory.Quicklinks))
            {
                _ = _core.Index.RefreshAsync();
            }
        });
    }

    // MARK: - Folder Transport

    private static (List<EncryptedRecordEnvelope> Envelopes, VaultIndexDocument? Index) ReadRemoteFromFolder(string folderPath)
    {
        var fullDir = Path.GetFullPath(folderPath);
        Directory.CreateDirectory(fullDir);

        var envelopes = new List<EncryptedRecordEnvelope>();
        foreach (var file in Directory.EnumerateFiles(fullDir, "*" + RecordFileExtension, SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(file);
            if (string.IsNullOrWhiteSpace(name) || name.StartsWith('.')) continue;

            try
            {
                var raw = File.ReadAllText(file, Encoding.UTF8);
                var env = JsonSerializer.Deserialize<EncryptedRecordEnvelope>(raw, WireJsonOptions);
                if (env is not null && !string.IsNullOrWhiteSpace(env.Key) && env.Category != SyncCategory.None)
                {
                    envelopes.Add(env);
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                Log.Write($"cloudsync skipped unreadable folder record '{name}': {ex.Message}");
            }
        }

        VaultIndexDocument? index = null;
        var indexPath = Path.Combine(fullDir, VaultIndexFileName);
        if (File.Exists(indexPath))
        {
            try
            {
                index = JsonSerializer.Deserialize<VaultIndexDocument>(File.ReadAllText(indexPath, Encoding.UTF8), WireJsonOptions);
            }
            catch
            {
                index = null;
            }
        }

        return (envelopes, index);
    }

    private static void WriteFolderFileAtomically(string folderPath, string fileName, string content)
    {
        var fullDir = Path.GetFullPath(folderPath);
        Directory.CreateDirectory(fullDir);
        var target = Path.Combine(fullDir, fileName);
        AtomicFile.WriteAllText(target, content);
    }

    // MARK: - WebDAV Transport (GET / PUT + Basic Auth)

    private async Task<(List<EncryptedRecordEnvelope> Envelopes, VaultIndexDocument? Index)> ReadRemoteFromWebDavAsync(
        CloudSyncSettings cfg,
        CancellationToken ct)
    {
        var indexRaw = await GetWebDavTextOrNullAsync(cfg, VaultIndexFileName, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(indexRaw))
        {
            return ([], null);
        }

        VaultIndexDocument? index;
        try
        {
            index = JsonSerializer.Deserialize<VaultIndexDocument>(indexRaw, WireJsonOptions);
        }
        catch (JsonException)
        {
            index = null;
        }

        var envelopes = new List<EncryptedRecordEnvelope>();
        if (index?.RecordFiles is not { Count: > 0 })
        {
            return (envelopes, index);
        }

        foreach (var fileName in index.RecordFiles.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(fileName)
                || !fileName.EndsWith(RecordFileExtension, StringComparison.OrdinalIgnoreCase)
                || fileName.Contains('/') || fileName.Contains('\\') || fileName.Contains("..", StringComparison.Ordinal))
            {
                continue;
            }

            var raw = await GetWebDavTextOrNullAsync(cfg, fileName, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(raw)) continue;

            try
            {
                var env = JsonSerializer.Deserialize<EncryptedRecordEnvelope>(raw, WireJsonOptions);
                if (env is not null && !string.IsNullOrWhiteSpace(env.Key) && env.Category != SyncCategory.None)
                {
                    envelopes.Add(env);
                }
            }
            catch (JsonException ex)
            {
                Log.Write($"cloudsync skipped invalid WebDAV record '{fileName}': {ex.Message}");
            }
        }

        return (envelopes, index);
    }

    private async Task<string?> GetWebDavTextOrNullAsync(CloudSyncSettings cfg, string fileName, CancellationToken ct)
    {
        var targetUri = BuildWebDavFileUri(cfg.WebDavUrl!, fileName);
        using var request = new HttpRequestMessage(HttpMethod.Get, targetUri);
        ApplyWebDavAuth(request, cfg.WebDavUsername);

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"WebDAV GET '{fileName}' failed with HTTP {(int)response.StatusCode}.");
        }

        return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    private async Task PutWebDavTextAsync(CloudSyncSettings cfg, string fileName, string jsonContent, CancellationToken ct)
    {
        var targetUri = BuildWebDavFileUri(cfg.WebDavUrl!, fileName);
        using var request = new HttpRequestMessage(HttpMethod.Put, targetUri)
        {
            Content = new StringContent(jsonContent, Utf8NoBom, "application/json"),
        };
        ApplyWebDavAuth(request, cfg.WebDavUsername);

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"WebDAV PUT '{fileName}' failed with HTTP {(int)response.StatusCode}.");
        }
    }

    private static void ApplyWebDavAuth(HttpRequestMessage request, string? username)
    {
        var password = SecretVault.Get(WebDavPasswordVaultKey) ?? string.Empty;
        if (string.IsNullOrWhiteSpace(username) && string.IsNullOrEmpty(password)) return;

        var raw = $"{username ?? string.Empty}:{password}";
        var token = Convert.ToBase64String(Encoding.UTF8.GetBytes(raw));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
    }

    private static bool TryNormalizeWebDavBaseUri(string? rawUrl, out Uri? baseUri)
    {
        baseUri = null;
        if (string.IsNullOrWhiteSpace(rawUrl)) return false;

        var trimmed = rawUrl.Trim();
        if (!trimmed.EndsWith('/')) trimmed += "/";
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed)) return false;
        if (!parsed.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && !parsed.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        baseUri = parsed;
        return true;
    }

    private static Uri BuildWebDavFileUri(string rawBaseUrl, string fileName)
    {
        if (!TryNormalizeWebDavBaseUri(rawBaseUrl, out var baseUri) || baseUri is null)
        {
            throw new InvalidOperationException("Invalid WebDAV URL.");
        }
        return new Uri(baseUri, Uri.EscapeDataString(fileName));
    }

    // MARK: - Helpers

    private static VaultIndexDocument BuildMergedVaultIndex(
        VaultIndexDocument? remoteIndex,
        IReadOnlyList<EncryptedRecordEnvelope> remoteEnvelopes,
        IReadOnlyList<string> pushedFiles,
        SyncDeviceInfo localDevice,
        DateTimeOffset nowUtc)
    {
        var files = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        if (remoteIndex?.RecordFiles is not null)
        {
            foreach (var f in remoteIndex.RecordFiles)
            {
                if (!string.IsNullOrWhiteSpace(f)) files.Add(f);
            }
        }
        foreach (var env in remoteEnvelopes)
        {
            files.Add(BuildRecordFileName(env.Category, env.Key));
        }
        foreach (var f in pushedFiles)
        {
            files.Add(f);
        }

        var devices = new Dictionary<string, SyncDeviceInfo>(StringComparer.OrdinalIgnoreCase);
        if (remoteIndex?.Devices is not null)
        {
            foreach (var d in remoteIndex.Devices)
            {
                if (d is not null && !string.IsNullOrWhiteSpace(d.DeviceId))
                {
                    devices[d.DeviceId.Trim()] = d;
                }
            }
        }
        devices[localDevice.DeviceId] = localDevice;

        return new VaultIndexDocument
        {
            Version = 1,
            UpdatedUtc = nowUtc,
            RecordFiles = files.ToList(),
            Devices = devices.Values.OrderByDescending(d => d.LastSeenUtc).ToList(),
        };
    }

    private static string BuildRecordFileName(SyncCategory category, string key)
    {
        var canonical = SyncRecord.BuildAssociatedData(key, category);
        var hash = Convert.ToHexStringLower(SHA256.HashData(Utf8NoBom.GetBytes(canonical)));
        return $"{category.ToString().ToLowerInvariant()}-{hash[..16]}{RecordFileExtension}";
    }

    private static bool TryResolveConfinedMarkdownPath(string rootDir, string fileName, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(fileName)) return false;

        var trimmed = fileName.Trim();
        if (trimmed.StartsWith('.')
            || trimmed.Contains("..", StringComparison.Ordinal)
            || trimmed.IndexOfAny(['/', '\\', ':']) >= 0
            || trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || !trimmed.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            var rootFull = Path.GetFullPath(rootDir);
            var candidate = Path.GetFullPath(Path.Combine(rootFull, trimmed));
            var parent = Path.GetDirectoryName(candidate);
            if (parent is null
                || !string.Equals(
                    parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    rootFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            fullPath = candidate;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void WriteBytesAtomically(string targetPath, byte[] data)
    {
        var dir = Path.GetDirectoryName(targetPath)!;
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, $".{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(tmp, data);
            File.Move(tmp, targetPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }

    private void Notify(string glyph, string title, string? subtitle, bool isError)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_core.ShowHud is { } hud)
            {
                hud(glyph, title, subtitle);
            }
            else if (_core.Palette is not null)
            {
                var text = string.IsNullOrWhiteSpace(subtitle) ? title : $"{title} — {subtitle}";
                _core.Palette.ShowNotice(text, isError);
            }
        });
    }
}
