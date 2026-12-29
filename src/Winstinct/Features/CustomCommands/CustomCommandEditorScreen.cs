using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Winstinct.Core.CustomCommands;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.UI;
using Windows.System;
using MenuItem = Winstinct.Palette.MenuItem;

namespace Winstinct.Features.CustomCommands;

/// <summary>
/// Liquid Glass in-palette form for creating or editing a <see cref="CustomCommandEntry"/>.
/// </summary>
public sealed class CustomCommandEditorScreen : IPaletteScreen
{
    private static readonly CustomCommandShell[] ShellOrder =
    [
        CustomCommandShell.PowerShell,
        CustomCommandShell.Cmd,
        CustomCommandShell.Wsl,
        CustomCommandShell.Executable,
    ];

    private static readonly CustomCommandOutputMode[] OutputModeOrder =
    [
        CustomCommandOutputMode.FullOutput,
        CustomCommandOutputMode.Toast,
        CustomCommandOutputMode.Silent,
    ];

    private readonly AppCore _core;
    private readonly IPaletteHost _host;
    private readonly CustomCommandEntry? _existing;

    private readonly ScrollViewer _root;
    private readonly TextBlock _headingText;
    private readonly TextBlock _subtitleText;
    private readonly ContentControl _errorHost;
    private readonly List<TextBlock> _fieldLabels = [];
    private readonly List<Control> _focusOrder = [];

    private readonly TextBox _nameBox;
    private readonly ComboBox _shellCombo;
    private readonly ComboBox _outputModeCombo;
    private readonly TextBox _commandBox;
    private readonly TextBlock _commandHint;
    private readonly TextBox _workingDirBox;
    private readonly TextBox _aliasBox;
    private readonly TextBox _argumentsBox;
    private readonly CheckBox _confirmCheck;
    private readonly CheckBox _pinnedCheck;
    private readonly Button _cancelButton;
    private readonly Button _saveButton;

    private string? _errorMessage;
    private PaletteTheme _theme;
    private bool _initialized;

    public string Placeholder => "";
    public bool ShowSearchBox => false;
    public IReadOnlyList<Row> Rows => [];
    public Control CustomBody => _root;
    public string CustomPrimaryTitle => L.Save;
    public event Action? RowsChanged { add { } remove { } }

    public CustomCommandEditorScreen(AppCore core, IPaletteHost host, CustomCommandEntry? existing = null)
    {
        _core = core;
        _host = host;
        _existing = existing;
        _theme = host.CurrentTheme;

        var form = new StackPanel { Spacing = 11 };

        // Header
        var headerStack = new StackPanel { Spacing = 2 };
        _headingText = new TextBlock
        {
            Text = existing is null ? L.CreateCustomCommand : L.T("Edit Custom Command", "编辑自定义命令"),
            FontSize = 17,
            FontWeight = FontWeight.SemiBold,
        };
        _subtitleText = new TextBlock
        {
            Text = L.T(
                "Run PowerShell, CMD, WSL, or native executables right from Winstinct with ANSI output.",
                "在 Winstinct 中直接运行 PowerShell、CMD、WSL 或可执行程序，支持实时 ANSI 终端输出。"),
            FontSize = 12,
        };
        headerStack.Children.Add(_headingText);
        headerStack.Children.Add(_subtitleText);
        form.Children.Add(headerStack);

        // Validation banner
        _errorHost = new ContentControl { IsVisible = false };
        form.Children.Add(_errorHost);

        // Name
        _nameBox = PreviewUi.CreateFormTextBox(
            watermark: L.T("e.g. Flush DNS Cache, Deploy Staging", "例如：刷新 DNS 缓存、查看本机 IP"),
            text: existing?.Name);
        _nameBox.TextChanged += (_, _) => ClearError();
        form.Children.Add(MakeFieldBlock(L.Name, _nameBox));

        // Shell + OutputMode (2 columns)
        var modeGrid = new Grid { ColumnSpacing = 12 };
        modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _shellCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = 32,
            FontSize = 13,
            ItemsSource = ShellOrder.Select(CustomCommandsFeature.DescribeShell).ToList(),
            SelectedIndex = Math.Max(0, Array.IndexOf(ShellOrder, existing?.Shell ?? CustomCommandShell.PowerShell)),
        };
        modeGrid.Children.Add(MakeComboBlock(L.T("Shell", "执行环境"), _shellCombo));

        _outputModeCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = 32,
            FontSize = 13,
            ItemsSource = OutputModeOrder.Select(CustomCommandsFeature.DescribeOutputMode).ToList(),
            SelectedIndex = Math.Max(0, Array.IndexOf(OutputModeOrder, existing?.OutputMode ?? CustomCommandOutputMode.FullOutput)),
        };
        var outBlock = MakeComboBlock(L.T("Output Mode", "输出模式"), _outputModeCombo);
        Grid.SetColumn(outBlock, 1);
        modeGrid.Children.Add(outBlock);
        form.Children.Add(modeGrid);

        // Command text (multi-line monospace)
        _commandBox = PreviewUi.CreateFormTextBox(
            watermark: L.T("e.g. Get-Date or C:\\Scripts\\deploy.ps1", "例如：Get-Date 或 C:\\Scripts\\deploy.ps1"),
            text: existing?.Command,
            multiline: true,
            monospace: true,
            fontSize: 13);
        _commandBox.MinHeight = 58;
        _commandBox.MaxHeight = 112;
        _commandBox.TextChanged += (_, _) => ClearError();
        var commandStack = new StackPanel { Spacing = 4 };
        commandStack.Children.Add(MakeFieldBlock(
            L.T("Command or Script Path", "命令或脚本路径"),
            _commandBox,
            padding: new Thickness(10, 8),
            minHeight: 74));

        _commandHint = new TextBlock
        {
            FontSize = 11.5,
            Text = L.T(
                "Tip: Up to 3 arguments are passed safely via $env:WINSTINCT_ARG_1..3, %WINSTINCT_ARG_1..3%, or $1..$3.",
                "提示：最多支持 3 个参数，通过 $env:WINSTINCT_ARG_1..3、%WINSTINCT_ARG_1..3% 或 $1..$3 安全传入。"),
            TextWrapping = TextWrapping.Wrap,
        };
        commandStack.Children.Add(_commandHint);
        form.Children.Add(commandStack);

        // Working Directory + Alias (2 columns)
        var metaGrid = new Grid { ColumnSpacing = 12 };
        metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
        metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.7, GridUnitType.Star) });

        _workingDirBox = PreviewUi.CreateFormTextBox(
            watermark: L.T("Optional folder path", "可选目录路径"),
            text: existing?.WorkingDirectory,
            monospace: true,
            fontSize: 13);
        metaGrid.Children.Add(MakeFieldBlock(L.T("Working Directory", "工作目录"), _workingDirBox));

        _aliasBox = PreviewUi.CreateFormTextBox(
            watermark: L.T("e.g. dns, ip", "例如：dns、ip"),
            text: existing?.EffectiveAlias);
        var aliasBlock = MakeFieldBlock(L.T("Alias", "别名"), _aliasBox);
        Grid.SetColumn(aliasBlock, 1);
        metaGrid.Children.Add(aliasBlock);
        form.Children.Add(metaGrid);

        // Optional Arguments (comma-separated, up to 3)
        _argumentsBox = PreviewUi.CreateFormTextBox(
            watermark: L.T("e.g. Host, Port", "例如：Host, Port"),
            text: existing is { Arguments.Count: > 0 }
                ? string.Join(", ", existing.Arguments.Select(a => a.Name))
                : null);
        form.Children.Add(MakeFieldBlock(
            L.T("Arguments (optional, up to 3, comma-separated)", "参数列表（可选，最多 3 个，用逗号分隔）"),
            _argumentsBox));

        // Toggles + Buttons
        var footerRow = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        footerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var toggles = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, VerticalAlignment = VerticalAlignment.Center };
        _confirmCheck = new CheckBox
        {
            Content = L.T("Confirm before running", "运行前确认"),
            IsChecked = existing?.RequiresConfirmation ?? false,
            FontSize = 12.5,
        };
        _pinnedCheck = new CheckBox
        {
            Content = L.Pin,
            IsChecked = existing?.IsPinned ?? false,
            FontSize = 12.5,
        };
        toggles.Children.Add(_confirmCheck);
        toggles.Children.Add(_pinnedCheck);
        footerRow.Children.Add(toggles);

        var buttonRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        _cancelButton = PreviewUi.CreateModalButton(L.Cancel, ModalButtonRole.Cancel, Cancel);
        _saveButton = PreviewUi.CreateModalButton(L.Save, ModalButtonRole.Primary, Save);

        buttonRow.Children.Add(_cancelButton);
        buttonRow.Children.Add(_saveButton);
        Grid.SetColumn(buttonRow, 1);
        footerRow.Children.Add(buttonRow);
        form.Children.Add(footerRow);

        _focusOrder.AddRange([_nameBox, _shellCombo, _outputModeCombo, _commandBox, _workingDirBox, _aliasBox, _argumentsBox, _confirmCheck, _pinnedCheck, _cancelButton, _saveButton]);

        _root = new ScrollViewer
        {
            Focusable = false,
            Padding = new Thickness(22, 8, 22, 16),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = form,
        };
        EdgeDissolve.AttachToScrollViewer(_root, topBand: 32, bottomBand: 28);

        ApplyTheme(_theme);
    }

    public void Update(string query)
    {
        if (!_initialized)
        {
            _initialized = true;
            if (_existing is null && !string.IsNullOrWhiteSpace(query))
            {
                _nameBox.Text = query.Trim();
            }
            Dispatcher.UIThread.Post(() =>
            {
                _nameBox.Focus();
                _nameBox.CaretIndex = _nameBox.Text?.Length ?? 0;
            }, DispatcherPriority.Input);
        }
    }

    public string PrimaryTitle(Row row) => L.Save;
    public void Activate(Row row) => Save();
    public IReadOnlyList<MenuItem> Actions(Row row) => CustomActions();
    public void ActivateCustomPrimary() => Save();

    public IReadOnlyList<MenuItem> CustomActions() =>
    [
        new MenuItem(L.Save, "\uE74E", Save) { Shortcut = new Chord(VirtualKey.S, Control: true) },
        new MenuItem(L.Cancel, "\uE711", Cancel) { StartsSection = true },
    ];

    public bool HandleKeyDown(KeyEventArgs e)
    {
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        if (ctrl && !alt && !shift && (e.Key == Key.S || e.Key == Key.Enter))
        {
            Save();
            return true;
        }

        if (!ctrl && !alt && e.Key == Key.Tab)
        {
            CycleFocus(shift ? -1 : 1);
            return true;
        }

        if (!ctrl && !alt && !shift && e.Key == Key.Enter)
        {
            if (_commandBox.IsFocused || _shellCombo.IsDropDownOpen || _outputModeCombo.IsDropDownOpen)
            {
                return false;
            }
            if (e.Source is Control src && src == _cancelButton) return false;
            Save();
            return true;
        }

        return false;
    }

    public void OnThemeChanged(PaletteTheme theme) => ApplyTheme(theme);
    public void Deactivate() { }

    private void Save()
    {
        var name = (_nameBox.Text ?? "").Trim();
        var command = (_commandBox.Text ?? "").Trim();
        var workingDir = (_workingDirBox.Text ?? "").Trim();
        var alias = (_aliasBox.Text ?? "").Trim();
        var shell = ShellOrder[Math.Clamp(_shellCombo.SelectedIndex, 0, ShellOrder.Length - 1)];
        var outputMode = OutputModeOrder[Math.Clamp(_outputModeCombo.SelectedIndex, 0, OutputModeOrder.Length - 1)];
        var requiresConfirm = _confirmCheck.IsChecked == true;
        var isPinned = _pinnedCheck.IsChecked == true;

        if (name.Length == 0)
        {
            ShowError(L.T("Please enter a command name.", "请输入自定义命令名称。"));
            _nameBox.Focus();
            return;
        }

        if (command.Length == 0)
        {
            ShowError(L.T("Please enter a command or script file path.", "请输入命令内容或脚本路径。"));
            _commandBox.Focus();
            return;
        }

        if (!_core.CustomCommands.IsAvailable)
        {
            ShowError(_core.CustomCommands.LoadError ?? L.T("Custom commands store is unavailable.", "自定义命令存储当前不可用。"));
            return;
        }

        var args = ParseArgumentsList(_argumentsBox.Text, _existing?.Arguments);

        try
        {
            CustomCommandEntry saved;
            if (_existing is not null)
            {
                var updated = _existing with
                {
                    Name = name,
                    Command = command,
                    Shell = shell,
                    OutputMode = outputMode,
                    WorkingDirectory = workingDir.Length == 0 ? null : workingDir,
                    Arguments = args,
                    RequiresConfirmation = requiresConfirm,
                    Alias = alias.Length == 0 ? null : alias,
                    IsPinned = isPinned,
                };
                saved = _core.CustomCommands.Update(updated);
            }
            else
            {
                var now = DateTimeOffset.UtcNow;
                var created = new CustomCommandEntry(
                    Id: "",
                    Name: name,
                    Command: command,
                    Shell: shell,
                    OutputMode: outputMode,
                    WorkingDirectory: workingDir.Length == 0 ? null : workingDir,
                    Arguments: args,
                    RequiresConfirmation: requiresConfirm,
                    Alias: alias.Length == 0 ? null : alias,
                    IconGlyph: null,
                    IconTint: null,
                    IsEnabled: true,
                    IsPinned: isPinned,
                    CreatedAt: now,
                    UpdatedAt: now);
                saved = _core.CustomCommands.Add(created);
            }

            _host.ShowNotice(L.T($"Saved \"{saved.Name}\"", $"已保存“{saved.Name}”"));
            Cancel();
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    private static IReadOnlyList<CustomCommandArgument> ParseArgumentsList(
        string? raw,
        IReadOnlyList<CustomCommandArgument>? existingArgs)
    {
        if (string.IsNullOrWhiteSpace(raw)) return [];

        var existingByName = (existingArgs ?? [])
            .GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var result = new List<CustomCommandArgument>(CustomCommandEntry.MaxArguments);
        foreach (var part in raw.Split([',', '，'], StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = part.Trim();
            if (trimmed.Length == 0) continue;

            if (existingByName.TryGetValue(trimmed, out var preserved))
            {
                result.Add(preserved);
            }
            else
            {
                result.Add(new CustomCommandArgument(trimmed));
            }

            if (result.Count >= CustomCommandEntry.MaxArguments) break;
        }

        return result;
    }

    private void Cancel()
    {
        if (!_host.PopScreen())
        {
            _host.Dismiss();
        }
    }

    private void ShowError(string message)
    {
        _errorMessage = message;
        _errorHost.Content = PreviewUi.CreateNoticeBanner("\uEA39", message, NoticeBannerTone.Danger, _theme);
        _errorHost.IsVisible = true;
    }

    private void ClearError()
    {
        if (_errorHost.IsVisible)
        {
            _errorHost.IsVisible = false;
            _errorHost.Content = null;
            _errorMessage = null;
        }
    }

    private void CycleFocus(int direction)
    {
        var idx = -1;
        for (var i = 0; i < _focusOrder.Count; i++)
        {
            if (_focusOrder[i].IsFocused)
            {
                idx = i;
                break;
            }
        }
        var next = idx < 0 ? 0 : (idx + direction + _focusOrder.Count) % _focusOrder.Count;
        var target = _focusOrder[next];
        target.Focus();
        if (target is TextBox tb) tb.CaretIndex = tb.Text?.Length ?? 0;
    }

    private StackPanel MakeComboBlock(string label, ComboBox combo)
    {
        var labelBlock = new TextBlock { Text = label, FontSize = 12, FontWeight = FontWeight.SemiBold };
        _fieldLabels.Add(labelBlock);
        var stack = new StackPanel { Spacing = 5 };
        stack.Children.Add(labelBlock);
        stack.Children.Add(combo);
        return stack;
    }

    private StackPanel MakeFieldBlock(string label, TextBox textBox, Thickness? padding = null, double? minHeight = null)
    {
        var labelBlock = new TextBlock { Text = label, FontSize = 12, FontWeight = FontWeight.SemiBold };
        _fieldLabels.Add(labelBlock);

        var stack = new StackPanel { Spacing = 5 };
        stack.Children.Add(labelBlock);
        stack.Children.Add(PreviewUi.CreateFormField(textBox, padding: padding, minHeight: minHeight));
        return stack;
    }

    private void ApplyTheme(PaletteTheme theme)
    {
        _theme = theme;
        _headingText.Foreground = theme.TextPrimary;
        _subtitleText.Foreground = theme.TextSecondary;
        _commandHint.Foreground = theme.TextTertiary;

        if (_errorHost.IsVisible && !string.IsNullOrEmpty(_errorMessage))
        {
            _errorHost.Content = PreviewUi.CreateNoticeBanner("\uEA39", _errorMessage, NoticeBannerTone.Danger, theme);
        }

        foreach (var label in _fieldLabels) label.Foreground = theme.TextSecondary;
    }
}
