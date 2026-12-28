using System.Text;
using Avalonia.Threading;
using Spotright.Core.Extensions;
using Spotright.Palette;
using Spotright.Services;

namespace Spotright.Features.Extensions;

/// <summary>
/// Entry point for Spotright's out-of-process Extensions platform: creates <see cref="ExtensionsScreen"/>,
/// launches <see cref="ExtensionViewScreen"/> or <see cref="ExtensionCommandMode.NoView"/> commands,
/// and scaffolds a ready-to-run PowerShell NDJSON JSON-RPC sample extension.
/// </summary>
public static class ExtensionsFeature
{
    public const string SampleExtensionId = "hello-spotright";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static IPaletteScreen CreateScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        return new ExtensionsScreen(core, host);
    }

    public static IPaletteScreen CreateViewScreen(
        AppCore core,
        IPaletteHost host,
        RegisteredExtension extension,
        ExtensionCommandManifest command,
        IReadOnlyDictionary<string, string>? arguments = null)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(extension);
        ArgumentNullException.ThrowIfNull(command);
        return new ExtensionViewScreen(core, host, extension, command, arguments);
    }

    /// <summary>Executes an extension command, opening <see cref="ExtensionViewScreen"/> for View modes or running headlessly for NoView.</summary>
    public static void RunCommand(
        AppCore core,
        IPaletteHost host,
        RegisteredExtension extension,
        ExtensionCommandManifest command,
        IReadOnlyDictionary<string, string>? arguments = null)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(extension);
        ArgumentNullException.ThrowIfNull(command);

        if (!extension.IsEnabled)
        {
            host.ShowNotice(L.T("Extension is disabled.", "插件已禁用。"), isError: true);
            return;
        }

        if (command.Mode == ExtensionCommandMode.NoView)
        {
            RunNoViewCommandAsync(core, host, extension, command, arguments);
            return;
        }

        host.PushScreen(new ExtensionViewScreen(core, host, extension, command, arguments));
    }

    /// <summary>
    /// Scaffolds a working PowerShell NDJSON JSON-RPC 2.0 sample extension in
    /// <c>AppPaths.ExtensionsDir\hello-spotright</c> with <c>manifest.json</c> and <c>index.ps1</c>,
    /// enables its sample permissions, and rescans <see cref="AppCore.Extensions"/>.
    /// </summary>
    public static string CreateSampleExtension(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);

        var targetDir = Path.Combine(AppPaths.ExtensionsDir, SampleExtensionId);
        Directory.CreateDirectory(targetDir);

        var manifest = new ExtensionManifest(
            Id: SampleExtensionId,
            Name: "Hello Spotright",
            Version: "1.0.0",
            Author: "Spotright",
            Description: "Interactive sample extension demonstrating List + Markdown Detail, Form, Grid, and NoView commands over JSON-RPC 2.0 NDJSON.",
            EntryPoint: "index.ps1",
            Runtime: ExtensionRuntimeKind.PowerShell,
            Permissions: ExtensionPermission.Notifications | ExtensionPermission.Clipboard,
            Commands:
            [
                new ExtensionCommandManifest(
                    Name: "hello-list",
                    Title: "Hello Spotright",
                    Subtitle: "Interactive List + Markdown Detail + Actions",
                    Mode: ExtensionCommandMode.View,
                    Arguments: []),
                new ExtensionCommandManifest(
                    Name: "greeting-form",
                    Title: "Greeting Form",
                    Subtitle: "Sample Form view with live field submission",
                    Mode: ExtensionCommandMode.View,
                    Arguments: []),
                new ExtensionCommandManifest(
                    Name: "quick-grid",
                    Title: "Quick Tools Grid",
                    Subtitle: "Sample 2D Grid tile view",
                    Mode: ExtensionCommandMode.View,
                    Arguments: []),
                new ExtensionCommandManifest(
                    Name: "hello-toast",
                    Title: "Send Hello Toast",
                    Subtitle: "No-view command firing host/toast",
                    Mode: ExtensionCommandMode.NoView,
                    Arguments: []),
            ],
            DirectoryPath: targetDir);

        var manifestPath = Path.Combine(targetDir, ExtensionRegistryStore.ManifestFileName);
        var scriptPath = Path.Combine(targetDir, "index.ps1");

        File.WriteAllText(manifestPath, ExtensionManifestCodec.Serialize(manifest), Utf8NoBom);
        File.WriteAllText(scriptPath, SamplePowerShellScript, Utf8NoBom);

        core.Extensions.SetEnabled(SampleExtensionId, true);
        core.Extensions.GrantPermission(SampleExtensionId, ExtensionPermission.Notifications | ExtensionPermission.Clipboard);
        core.Extensions.Scan();

        return targetDir;
    }

    private static void RunNoViewCommandAsync(
        AppCore core,
        IPaletteHost host,
        RegisteredExtension extension,
        ExtensionCommandManifest command,
        IReadOnlyDictionary<string, string>? arguments)
    {
        host.ShowNotice(L.T($"Running {command.Title}…", $"正在运行 {command.Title}…"));

        _ = Task.Run(async () =>
        {
            using var procHost = new ExtensionProcessHost(core, extension.Manifest);
            procHost.PermissionDenied += (method, perm) => Dispatcher.UIThread.Post(() =>
                host.ShowNotice(
                    L.T($"Blocked {method}: grant '{perm}' permission in Extensions",
                        $"已拦截 {method}：请在插件管理中授予“{perm}”权限"),
                    isError: true));

            try
            {
                var outcome = await procHost.InvokeActionAsync(
                    command.Name,
                    actionId: "run",
                    arguments: arguments).ConfigureAwait(false);

                Dispatcher.UIThread.Post(() =>
                {
                    if (!string.IsNullOrWhiteSpace(outcome.Message))
                    {
                        host.ShowNotice(outcome.Message);
                    }
                    if (outcome.ClosePalette)
                    {
                        host.Dismiss();
                    }
                });
            }
            catch (Exception ex)
            {
                Log.Write($"ext[{extension.Manifest.Id}] noView '{command.Name}' failed: {ex.Message}");
                Dispatcher.UIThread.Post(() => host.ShowNotice(ex.Message, isError: true));
            }
        });
    }

    private const string SamplePowerShellScript = """
$ErrorActionPreference = 'Stop'
[Console]::InputEncoding = [System.Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
$OutputEncoding = [System.Text.UTF8Encoding]::new($false)

$G_EXT     = [string][char]0xEA86
$G_COPY    = [string][char]0xE8C8
$G_BELL    = [string][char]0xEA8F
$G_DOC     = [string][char]0xE8A5
$G_SYS     = [string][char]0xE770
$G_REFRESH = [string][char]0xE72C
$G_CODE    = [string][char]0xE943
$G_EDIT    = [string][char]0xE70F
$G_GRID    = [string][char]0xF0E2
$G_CHECK   = [string][char]0xE73E
$G_BACK    = [string][char]0xE72B
$G_LIST    = [string][char]0xE8FD
$G_CLOCK   = [string][char]0xE823

function Send-Frame($obj) {
    $json = $obj | ConvertTo-Json -Depth 12 -Compress
    [Console]::Out.WriteLine($json)
    [Console]::Out.Flush()
}

function Send-Notification([string]$method, $paramsObj) {
    Send-Frame @{
        jsonrpc = '2.0'
        method  = $method
        params  = $paramsObj
    }
}

function Build-ListView {
    $nowText = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')
    $guidText = [guid]::NewGuid().ToString()
    $psVer = $PSVersionTable.PSVersion.ToString()
    $bt = [string][char]96
    $fence = "$bt$bt$bt"
    return @{
        kind        = 'list'
        title       = 'Hello Spotright'
        placeholder = 'Filter sample extension items...'
        items       = @(
            @{
                id             = 'welcome'
                title          = 'Welcome to Spotright Extensions'
                subtitle       = 'Out-of-process JSON-RPC 2.0 over NDJSON'
                accessory      = 'PowerShell'
                glyph          = $G_EXT
                detailMarkdown = "# Hello from Spotright!`n`nThis live view is rendered natively in **Liquid Glass** from an out-of-process PowerShell script.`n`n- Protocol: ${bt}JSON-RPC 2.0 NDJSON${bt}`n- Process isolation: Win32 kill-on-close Job Object`n- Permissions: Dual-gate manifest + user grant`n`n${fence}json`n{ `"method`": `"ext/render`", `"runtime`": `"powershell`" }`n${fence}"
                actions        = @(
                    @{ id = 'copy-greeting'; title = 'Copy Greeting'; glyph = $G_COPY },
                    @{ id = 'notify-hello'; title = 'Send Toast Notification'; glyph = $G_BELL },
                    @{ id = 'open-detail'; title = 'Open Full Detail View'; glyph = $G_DOC }
                )
            },
            @{
                id             = 'system-info'
                title          = 'Machine & Runtime Snapshot'
                subtitle       = $env:COMPUTERNAME
                accessory      = "PS $psVer"
                glyph          = $G_SYS
                detailMarkdown = "## Environment Snapshot`n`n- **Machine**: ${bt}$env:COMPUTERNAME${bt}`n- **User**: ${bt}$env:USERNAME${bt}`n- **PowerShell**: ${bt}$psVer${bt}`n- **Local Time**: ${bt}$nowText${bt}`n`nPress **Enter** to copy this summary to your clipboard."
                actions        = @(
                    @{ id = 'copy-sysinfo'; title = 'Copy Environment Info'; glyph = $G_COPY },
                    @{ id = 'refresh'; title = 'Refresh Timestamp'; glyph = $G_REFRESH }
                )
            },
            @{
                id             = 'guid-gen'
                title          = 'Generate Fresh GUID'
                subtitle       = $guidText
                accessory      = 'UUID v4'
                glyph          = $G_CODE
                detailMarkdown = "## Random GUID`n`n${fence}text`n$guidText`n${fence}`n`nPress **Enter** to copy this GUID to clipboard."
                actions        = @(
                    @{ id = 'copy-guid'; title = 'Copy GUID'; glyph = $G_COPY },
                    @{ id = 'refresh'; title = 'Generate Another'; glyph = $G_REFRESH }
                )
            },
            @{
                id             = 'demo-form'
                title          = 'Open Sample Form View'
                subtitle       = 'Interactive fields -> ext/action'
                accessory      = 'Form'
                glyph          = $G_EDIT
                detailMarkdown = "## Declarative Form Demo`n`nDemonstrates **text**, **dropdown**, and **checkbox** fields rendered natively inside the Spotright palette."
                actions        = @(
                    @{ id = 'switch-form'; title = 'Open Form View'; glyph = $G_EDIT },
                    @{ id = 'switch-grid'; title = 'Open Grid View'; glyph = $G_GRID }
                )
            },
            @{
                id             = 'demo-grid'
                title          = 'Open Sample Grid View'
                subtitle       = '2D keyboard-navigable tiles'
                accessory      = 'Grid'
                glyph          = $G_GRID
                detailMarkdown = "## Declarative Grid Demo`n`nNavigate tiles with **Arrow keys** and press **Enter** to invoke tile actions."
                actions        = @(
                    @{ id = 'switch-grid'; title = 'Open Grid View'; glyph = $G_GRID },
                    @{ id = 'switch-form'; title = 'Open Form View'; glyph = $G_EDIT }
                )
            }
        )
        actions     = @(
            @{ id = 'refresh'; title = 'Refresh View'; glyph = $G_REFRESH },
            @{ id = 'notify-hello'; title = 'Send Hello Toast'; glyph = $G_BELL }
        )
    }
}

function Build-FormView {
    return @{
        kind           = 'form'
        title          = 'Spotright Greeting Form'
        detailMarkdown = 'Fill out the fields below and press **Generate Greeting** (or **Ctrl+Enter**) to send values back to `index.ps1`.'
        fields         = @(
            @{ id = 'name'; label = 'Your Name'; kind = 'text'; defaultValue = $env:USERNAME; placeholder = 'Enter a name...' },
            @{ id = 'tone'; label = 'Greeting Style'; kind = 'dropdown'; defaultValue = 'Friendly'; options = @('Friendly', 'Enthusiastic', 'Formal') },
            @{ id = 'copy'; label = 'Copy generated greeting to clipboard'; kind = 'checkbox'; defaultValue = 'true' }
        )
        actions        = @(
            @{ id = 'submit-form'; title = 'Generate Greeting'; glyph = $G_CHECK },
            @{ id = 'switch-list'; title = 'Back to List'; glyph = $G_BACK }
        )
    }
}

function Build-GridView {
    return @{
        kind        = 'grid'
        title       = 'Spotright Quick Tools'
        placeholder = 'Filter grid tiles...'
        items       = @(
            @{ id = 'tile-toast'; title = 'Hello Toast'; subtitle = 'host/toast'; glyph = $G_BELL; actions = @(@{ id = 'notify-hello'; title = 'Send Toast'; glyph = $G_BELL }, @{ id = 'switch-list'; title = 'Back to List'; glyph = $G_LIST }) },
            @{ id = 'tile-guid'; title = 'Copy GUID'; subtitle = 'New UUID v4'; glyph = $G_CODE; actions = @(@{ id = 'copy-guid'; title = 'Copy GUID'; glyph = $G_COPY }, @{ id = 'switch-list'; title = 'Back to List'; glyph = $G_LIST }) },
            @{ id = 'tile-time'; title = 'Copy ISO Time'; subtitle = (Get-Date).ToString('HH:mm:ss'); glyph = $G_CLOCK; actions = @(@{ id = 'copy-time'; title = 'Copy ISO Time'; glyph = $G_COPY }, @{ id = 'switch-list'; title = 'Back to List'; glyph = $G_LIST }) },
            @{ id = 'tile-sys'; title = 'System Info'; subtitle = $env:COMPUTERNAME; glyph = $G_SYS; actions = @(@{ id = 'copy-sysinfo'; title = 'Copy Info'; glyph = $G_COPY }, @{ id = 'switch-list'; title = 'Back to List'; glyph = $G_LIST }) },
            @{ id = 'tile-form'; title = 'Greeting Form'; subtitle = 'Switch to Form'; glyph = $G_EDIT; actions = @(@{ id = 'switch-form'; title = 'Open Form'; glyph = $G_EDIT }, @{ id = 'switch-list'; title = 'Back to List'; glyph = $G_LIST }) },
            @{ id = 'tile-list'; title = 'Back to List'; subtitle = 'Switch to List'; glyph = $G_LIST; actions = @(@{ id = 'switch-list'; title = 'Open List'; glyph = $G_LIST }, @{ id = 'notify-hello'; title = 'Send Toast'; glyph = $G_BELL }) }
        )
        actions     = @(
            @{ id = 'switch-list'; title = 'Back to List'; glyph = $G_LIST },
            @{ id = 'notify-hello'; title = 'Send Hello Toast'; glyph = $G_BELL }
        )
    }
}

function Build-DetailView([string]$title, [string]$markdown) {
    return @{
        kind           = 'detail'
        title          = $title
        detailMarkdown = $markdown
        actions        = @(
            @{ id = 'switch-list'; title = 'Back to List'; glyph = $G_LIST },
            @{ id = 'notify-hello'; title = 'Send Hello Toast'; glyph = $G_BELL }
        )
    }
}

while ($true) {
    $line = [Console]::In.ReadLine()
    if ($null -eq $line) { break }
    if ([string]::IsNullOrWhiteSpace($line)) { continue }

    try {
        $req = $line | ConvertFrom-Json
    }
    catch {
        continue
    }

    $id = $req.id
    $method = [string]$req.method
    $p = $req.params

    if ($method -eq 'ext/render') {
        $cmd = if ($p -and $p.command) { [string]$p.command } else { 'hello-list' }
        $view = switch ($cmd) {
            'greeting-form' { Build-FormView }
            'quick-grid'    { Build-GridView }
            default         { Build-ListView }
        }
        Send-Frame @{ jsonrpc = '2.0'; id = $id; result = $view }
        continue
    }

    if ($method -eq 'ext/action') {
        $actionId = if ($p -and $p.actionId) { [string]$p.actionId } else { 'run' }
        $bt = [string][char]96
        switch ($actionId) {
            'copy-greeting' {
                Send-Notification 'host/clipboard' @{ text = "Hello from Spotright Extensions on $env:COMPUTERNAME!" }
                Send-Notification 'host/toast' @{ title = 'Hello Spotright'; message = 'Copied greeting to clipboard' }
                Send-Frame @{ jsonrpc = '2.0'; id = $id; result = @{ message = 'Copied greeting!' } }
            }
            'copy-sysinfo' {
                $info = "Machine=$env:COMPUTERNAME; User=$env:USERNAME; PowerShell=$($PSVersionTable.PSVersion)"
                Send-Notification 'host/clipboard' @{ text = $info }
                Send-Notification 'host/toast' @{ title = 'Environment Copied'; message = $info }
                Send-Frame @{ jsonrpc = '2.0'; id = $id; result = @{ message = 'Copied environment info' } }
            }
            'copy-guid' {
                $g = [guid]::NewGuid().ToString()
                Send-Notification 'host/clipboard' @{ text = $g }
                Send-Notification 'host/toast' @{ title = 'GUID Copied'; message = $g }
                Send-Frame @{ jsonrpc = '2.0'; id = $id; result = @{ message = "Copied $g" } }
            }
            'copy-time' {
                $iso = (Get-Date).ToString('o')
                Send-Notification 'host/clipboard' @{ text = $iso }
                Send-Notification 'host/toast' @{ title = 'Timestamp Copied'; message = $iso }
                Send-Frame @{ jsonrpc = '2.0'; id = $id; result = @{ message = 'Copied ISO timestamp' } }
            }
            'open-detail' {
                $md = "# Spotright Extension Architecture`n`nExtensions run out-of-process over **stdin/stdout JSON-RPC 2.0 NDJSON**.`n`n- Supported runtimes: **Node**, **Deno**, **PowerShell**, **Executable**`n- Supported views: **List**, **Detail**, **Form**, **Grid**`n- Strict 8-second RPC timeout and Win32 Job Object isolation`n`n> Every host capability (${bt}host/toast${bt}, ${bt}host/clipboard${bt}, ${bt}host/open${bt}) is fail-closed until declared and granted."
                Send-Frame @{ jsonrpc = '2.0'; id = $id; result = (Build-DetailView 'Extension Architecture' $md) }
            }
            'switch-form' {
                Send-Frame @{ jsonrpc = '2.0'; id = $id; result = (Build-FormView) }
            }
            'switch-grid' {
                Send-Frame @{ jsonrpc = '2.0'; id = $id; result = (Build-GridView) }
            }
            'switch-list' {
                Send-Frame @{ jsonrpc = '2.0'; id = $id; result = (Build-ListView) }
            }
            'refresh' {
                Send-Frame @{ jsonrpc = '2.0'; id = $id; result = (Build-ListView) }
            }
            'submit-form' {
                $vals = $p.values
                $name = if ($vals -and $vals.name) { [string]$vals.name } else { 'Friend' }
                $tone = if ($vals -and $vals.tone) { [string]$vals.tone } else { 'Friendly' }
                $shouldCopy = $vals -and ([string]$vals.copy -eq 'true')
                $greeting = switch ($tone) {
                    'Enthusiastic' { "Welcome aboard, $name! Spotright extensions are live!" }
                    'Formal'       { "Greetings, $name. Spotright extension runtime is operational." }
                    default        { "Hello $name — welcome to Spotright Extensions!" }
                }
                if ($shouldCopy) {
                    Send-Notification 'host/clipboard' @{ text = $greeting }
                }
                Send-Notification 'host/toast' @{ title = 'Greeting Ready'; message = $greeting }
                $md = "# Greeting Generated`n`n> $greeting`n`n- **Style**: ${bt}$tone${bt}`n- **Copied to clipboard**: ${bt}$shouldCopy${bt}"
                Send-Frame @{ jsonrpc = '2.0'; id = $id; result = (Build-DetailView 'Greeting Result' $md) }
            }
            default {
                Send-Notification 'host/toast' @{ title = 'Hello from Spotright!'; message = "PowerShell JSON-RPC 2.0 extension ran at $((Get-Date).ToString('HH:mm:ss'))" }
                Send-Frame @{ jsonrpc = '2.0'; id = $id; result = @{ message = 'Sent Hello Toast!' } }
            }
        }
        continue
    }

    if ($null -ne $id) {
        Send-Frame @{
            jsonrpc = '2.0'
            id      = $id
            error   = @{ code = -32601; message = "Method not found: $method" }
        }
    }
}
""";
}
