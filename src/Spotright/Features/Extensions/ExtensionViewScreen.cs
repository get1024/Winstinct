using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Spotright.Core.Extensions;
using Spotright.Features.Notes;
using Spotright.Launcher;
using Spotright.Palette;
using Spotright.Services;
using Spotright.UI;
using Windows.System;
using MenuItem = Spotright.Palette.MenuItem;

namespace Spotright.Features.Extensions;

/// <summary>
/// Generic Liquid Glass <see cref="IPaletteScreen"/> dynamically rendering any Spotright extension's
/// declarative <see cref="ExtViewTree"/> (<see cref="ExtViewKind.List"/> with right Markdown detail preview,
/// <see cref="ExtViewKind.Detail"/>, <see cref="ExtViewKind.Form"/>, and <see cref="ExtViewKind.Grid"/>)
/// and routing user actions back to its out-of-process <see cref="ExtensionProcessHost"/>.
/// </summary>
public sealed class ExtensionViewScreen : IPaletteScreen
{
    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly FontFamily EmojiFont = new("Segoe UI Emoji, Segoe UI Symbol, Segoe UI");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    private static readonly IconTint[] ItemTints =
    [
        IconTint.Blue,
        IconTint.Purple,
        IconTint.Teal,
        IconTint.Orange,
        IconTint.Cyan,
        IconTint.Indigo,
        IconTint.Green,
        IconTint.Pink,
    ];

    private const int GridColumns = 4;

    private readonly AppCore _core;
    private readonly IPaletteHost _host;
    private readonly RegisteredExtension _extension;
    private readonly ExtensionCommandManifest _command;
    private readonly IReadOnlyDictionary<string, string>? _initialArguments;

    private ExtensionProcessHost? _processHost;
    private CancellationTokenSource? _screenCts;
    private CancellationTokenSource? _queryDebounceCts;

    private ExtViewTree? _tree;
    private string _query = string.Empty;
    private bool _loading;
    private bool _actionBusy;
    private string? _error;
    private bool _initialized;
    private long _renderSequence;

    private Control? _customBody;
    private readonly Dictionary<string, Func<string>> _formValueReaders = new(StringComparer.Ordinal);
    private IReadOnlyList<ExtListItem> _gridItems = [];
    private int _gridSelectedIndex = -1;
    private readonly List<Border> _gridTileBorders = [];
    private TextBlock? _gridDetailTitle;
    private TextBlock? _gridDetailSubtitle;
    private TextBlock? _gridDetailHint;

    public string Placeholder =>
        !string.IsNullOrWhiteSpace(_tree?.Placeholder)
            ? _tree!.Placeholder!
            : !string.IsNullOrWhiteSpace(_tree?.Title)
                ? L.T($"Filter {_tree!.Title}…", $"筛选 {_tree!.Title}…")
                : L.T($"Search {_command.Title}…", $"搜索 {_command.Title}…");

    public bool IsRoot => false;

    public bool UsesSplitPane =>
        _tree is { Kind: ExtViewKind.List } && HasDetailMarkdown(_tree) && _error is null;

    public bool ClickSelects => UsesSplitPane;

    public bool ShowSearchBox =>
        _tree is null or { Kind: ExtViewKind.List or ExtViewKind.Grid };

    public string? EmptyMessage =>
        L.T("No matching items from extension", "插件中无匹配项");

    public IReadOnlyList<Row> Rows { get; private set; } = [];
    public Control? CustomBody => _customBody;

    public string? CustomPrimaryTitle => ResolveCustomPrimaryTitle();

    public event Action? RowsChanged;

    public ExtensionViewScreen(
        AppCore core,
        IPaletteHost host,
        RegisteredExtension extension,
        ExtensionCommandManifest command,
        IReadOnlyDictionary<string, string>? initialArguments = null)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _extension = extension ?? throw new ArgumentNullException(nameof(extension));
        _command = command ?? throw new ArgumentNullException(nameof(command));
        _initialArguments = initialArguments;
    }

    public void Update(string query)
    {
        var nextQuery = query ?? string.Empty;
        var queryChanged = !string.Equals(_query, nextQuery, StringComparison.Ordinal);
        _query = nextQuery;

        if (!_initialized)
        {
            _initialized = true;
            _loading = true;
            _error = null;
            Rows = BuildListRows();
            StartProcessAndRenderAsync(query: _query, isInitial: true);
            return;
        }

        if (_tree is not null)
        {
            if (_tree.Kind == ExtViewKind.List)
            {
                Rows = BuildListRows();
            }
            else if (_tree.Kind == ExtViewKind.Grid)
            {
                RebuildCustomBody(_host.CurrentTheme, preserveGridSelection: !queryChanged);
                _host.RequestCustomBodyRefresh();
            }

            if (queryChanged && _tree.Kind is ExtViewKind.List or ExtViewKind.Grid)
            {
                ScheduleDebouncedRender(_query);
            }
        }
    }

    public string PrimaryTitle(Row row)
    {
        if (row is MessageRow { ActionTitle: { } title }) return title;
        if (row is CustomRow { Tag: ExtListItem item })
        {
            var primary = ResolvePrimaryAction(item);
            return primary?.Title ?? L.RunCommand;
        }
        return string.Empty;
    }

    public void Activate(Row row)
    {
        if (row is MessageRow { Perform: { } perform })
        {
            perform();
            return;
        }

        if (row is CustomRow { Tag: ExtListItem item })
        {
            var primary = ResolvePrimaryAction(item);
            if (primary is not null)
            {
                InvokeExtensionAction(primary, item.Id, formValues: null);
            }
            else
            {
                FileEffects.CopyText(item.Title);
                _host.ShowNotice(L.Copied);
            }
        }
    }

    public IReadOnlyList<MenuItem> Actions(Row row)
    {
        var menu = new List<MenuItem>();

        if (row is CustomRow { Tag: ExtListItem item })
        {
            var allActions = CombineActions(item.Actions, _tree?.Actions);
            for (var i = 0; i < allActions.Count; i++)
            {
                var action = allActions[i];
                var captured = action;
                menu.Add(new MenuItem(
                    captured.Title,
                    NormalizeMenuGlyph(captured.Glyph),
                    () => InvokeExtensionAction(captured, item.Id, formValues: null))
                {
                    Shortcut = i == 0
                        ? new Chord(VirtualKey.Enter)
                        : ParseShortcut(captured.Shortcut),
                    IsDestructive = captured.IsDestructive,
                    StartsSection = i > 0 && captured.IsDestructive,
                });
            }

            var detailMd = item.DetailMarkdown ?? _tree?.DetailMarkdown;
            if (!string.IsNullOrWhiteSpace(detailMd))
            {
                menu.Add(new MenuItem(L.T("Copy Detail Markdown", "复制详情 Markdown"), "\uE8C8", () =>
                {
                    FileEffects.CopyText(detailMd);
                    _host.ShowNotice(L.Copied);
                })
                {
                    Shortcut = new Chord(VirtualKey.C, Control: true, Shift: true),
                    StartsSection = menu.Count > 0,
                });
            }
        }
        else if (row is MessageRow { Perform: { } perform, ActionTitle: { } actionTitle })
        {
            menu.Add(new MenuItem(actionTitle, "\uE72C", perform) { Shortcut = new Chord(VirtualKey.Enter) });
        }

        menu.Add(new MenuItem(L.T("Refresh Extension View", "刷新插件视图"), "\uE72C", () => RefreshView())
        {
            Shortcut = new Chord(VirtualKey.R, Control: true),
            StartsSection = menu.Count > 0,
        });

        return menu;
    }

    public void ActivateCustomPrimary()
    {
        if (_tree is null) return;

        switch (_tree.Kind)
        {
            case ExtViewKind.Form:
            {
                var action = _tree.Actions.FirstOrDefault();
                var actionId = action?.Id ?? "submit";
                var values = CollectFormValues();
                InvokeExtensionAction(
                    action ?? new ExtAction(actionId, L.T("Submit", "提交"), "\uE73E", null),
                    itemId: null,
                    formValues: values);
                break;
            }

            case ExtViewKind.Detail:
            {
                var action = _tree.Actions.FirstOrDefault();
                if (action is not null)
                {
                    InvokeExtensionAction(action, itemId: null, formValues: null);
                }
                else if (!string.IsNullOrWhiteSpace(_tree.DetailMarkdown))
                {
                    FileEffects.CopyText(_tree.DetailMarkdown);
                    _host.ShowNotice(L.Copied);
                }
                break;
            }

            case ExtViewKind.Grid:
            {
                var item = SelectedGridItem;
                if (item is null) return;
                var action = ResolvePrimaryAction(item);
                if (action is not null)
                {
                    InvokeExtensionAction(action, item.Id, formValues: null);
                }
                else
                {
                    FileEffects.CopyText(item.Title);
                    _host.ShowNotice(L.Copied);
                }
                break;
            }
        }
    }

    public IReadOnlyList<MenuItem> CustomActions()
    {
        if (_tree is null) return [];
        var menu = new List<MenuItem>();

        if (_tree.Kind == ExtViewKind.Grid && SelectedGridItem is { } gridItem)
        {
            var combined = CombineActions(gridItem.Actions, _tree.Actions);
            for (var i = 0; i < combined.Count; i++)
            {
                var captured = combined[i];
                menu.Add(new MenuItem(
                    captured.Title,
                    NormalizeMenuGlyph(captured.Glyph),
                    () => InvokeExtensionAction(captured, gridItem.Id, formValues: null))
                {
                    Shortcut = i == 0 ? new Chord(VirtualKey.Enter) : ParseShortcut(captured.Shortcut),
                    IsDestructive = captured.IsDestructive,
                    StartsSection = i > 0 && captured.IsDestructive,
                });
            }
        }
        else if (_tree.Kind == ExtViewKind.Form)
        {
            var actions = _tree.Actions.Count > 0
                ? _tree.Actions
                : [new ExtAction("submit", L.T("Submit", "提交"), "\uE73E", null)];

            for (var i = 0; i < actions.Count; i++)
            {
                var captured = actions[i];
                menu.Add(new MenuItem(
                    captured.Title,
                    NormalizeMenuGlyph(captured.Glyph),
                    () => InvokeExtensionAction(captured, itemId: null, formValues: CollectFormValues()))
                {
                    Shortcut = i == 0 ? new Chord(VirtualKey.Enter, Control: true) : ParseShortcut(captured.Shortcut),
                    IsDestructive = captured.IsDestructive,
                    StartsSection = i > 0 && captured.IsDestructive,
                });
            }
        }
        else if (_tree.Kind == ExtViewKind.Detail)
        {
            for (var i = 0; i < _tree.Actions.Count; i++)
            {
                var captured = _tree.Actions[i];
                menu.Add(new MenuItem(
                    captured.Title,
                    NormalizeMenuGlyph(captured.Glyph),
                    () => InvokeExtensionAction(captured, itemId: null, formValues: null))
                {
                    Shortcut = i == 0 ? new Chord(VirtualKey.Enter) : ParseShortcut(captured.Shortcut),
                    IsDestructive = captured.IsDestructive,
                    StartsSection = i > 0 && captured.IsDestructive,
                });
            }

            if (!string.IsNullOrWhiteSpace(_tree.DetailMarkdown))
            {
                menu.Add(new MenuItem(L.T("Copy Markdown", "复制 Markdown"), "\uE8C8", () =>
                {
                    FileEffects.CopyText(_tree.DetailMarkdown);
                    _host.ShowNotice(L.Copied);
                })
                {
                    Shortcut = new Chord(VirtualKey.C, Control: true),
                    StartsSection = menu.Count > 0,
                });
            }
        }

        menu.Add(new MenuItem(L.T("Refresh Extension View", "刷新插件视图"), "\uE72C", () => RefreshView())
        {
            Shortcut = new Chord(VirtualKey.R, Control: true),
            StartsSection = menu.Count > 0,
        });

        return menu;
    }

    public Control? BuildPreview(Row? selectedRow, PaletteTheme theme)
    {
        if (_tree is null || _tree.Kind != ExtViewKind.List) return null;

        var item = selectedRow is CustomRow { Tag: ExtListItem listItem } ? listItem : null;
        var markdown = item?.DetailMarkdown ?? _tree.DetailMarkdown;
        if (string.IsNullOrWhiteSpace(markdown) && item is null)
        {
            return null;
        }

        var stack = new StackPanel { Spacing = 12 };

        if (item is not null)
        {
            var header = new StackPanel { Spacing = 4 };
            header.Children.Add(new TextBlock
            {
                Text = item.Title,
                FontSize = 17,
                FontWeight = FontWeight.SemiBold,
                Foreground = theme.TextPrimary,
                TextWrapping = TextWrapping.Wrap,
            });

            if (!string.IsNullOrWhiteSpace(item.Subtitle) || !string.IsNullOrWhiteSpace(item.Accessory))
            {
                var metaRow = new WrapPanel { Orientation = Orientation.Horizontal };
                if (!string.IsNullOrWhiteSpace(item.Subtitle))
                {
                    metaRow.Children.Add(new TextBlock
                    {
                        Text = item.Subtitle,
                        FontSize = 12.5,
                        Foreground = theme.TextSecondary,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 8, 2),
                    });
                }
                if (!string.IsNullOrWhiteSpace(item.Accessory))
                {
                    metaRow.Children.Add(MakePill(item.Accessory, theme));
                }
                header.Children.Add(metaRow);
            }

            stack.Children.Add(header);
        }

        if (!string.IsNullOrWhiteSpace(markdown))
        {
            stack.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
                Background = theme.CardFill,
                BorderBrush = theme.CardStroke,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 10),
                Child = NoteMarkdownRenderer.Build(markdown, theme, compact: true),
            });
        }

        return new ScrollViewer
        {
            Focusable = false,
            Padding = new Thickness(16, 10, 16, 14),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = stack,
        };
    }

    public bool HandleKeyDown(KeyEventArgs e)
    {
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);

        if (ctrl && !shift && !alt && e.Key == Key.R)
        {
            RefreshView();
            return true;
        }

        if (_tree?.Kind == ExtViewKind.Form && ctrl && !shift && !alt && e.Key == Key.Enter)
        {
            ActivateCustomPrimary();
            return true;
        }

        if (_tree?.Kind == ExtViewKind.Grid && !ctrl && !alt && !shift && _gridItems.Count > 0)
        {
            switch (e.Key)
            {
                case Key.Left:
                    MoveGridSelection(-1);
                    return true;
                case Key.Right:
                    MoveGridSelection(1);
                    return true;
                case Key.Up:
                    MoveGridSelection(-GridColumns);
                    return true;
                case Key.Down:
                    MoveGridSelection(GridColumns);
                    return true;
                case Key.Enter:
                    ActivateCustomPrimary();
                    return true;
            }
        }

        return false;
    }

    public void OnThemeChanged(PaletteTheme theme)
    {
        if (_tree is not null && _tree.Kind != ExtViewKind.List)
        {
            RebuildCustomBody(theme, preserveGridSelection: true);
            _host.RequestCustomBodyRefresh();
        }
    }

    public void Deactivate()
    {
        _initialized = false;
        CancelPendingWork();
        DisposeProcessHost();
    }

    // MARK: - Process Lifecycle & RPC

    private void EnsureProcessHost()
    {
        if (_processHost is not null) return;
        _screenCts?.Dispose();
        _screenCts = new CancellationTokenSource();

        var host = new ExtensionProcessHost(_core, _extension.Manifest);
        host.PermissionDenied += OnPermissionDenied;
        _processHost = host;
    }

    private void OnPermissionDenied(string method, ExtensionPermission required)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _host.ShowNotice(
                L.T($"Blocked {method}: grant '{required}' permission in Extensions",
                    $"已拦截 {method}：请在插件管理中授予“{required}”权限"),
                isError: true);
        });
    }

    private void RefreshView()
    {
        _error = null;
        _loading = true;
        StartProcessAndRenderAsync(_query, isInitial: false);
    }

    private void ScheduleDebouncedRender(string query)
    {
        try { _queryDebounceCts?.Cancel(); } catch { }
        try { _queryDebounceCts?.Dispose(); } catch { }

        var debounceCts = new CancellationTokenSource();
        _queryDebounceCts = debounceCts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(220, debounceCts.Token).ConfigureAwait(false);
                if (debounceCts.Token.IsCancellationRequested) return;
                Dispatcher.UIThread.Post(() =>
                {
                    if (!_initialized || !string.Equals(_query, query, StringComparison.Ordinal)) return;
                    StartProcessAndRenderAsync(query, isInitial: false);
                });
            }
            catch (OperationCanceledException)
            {
                // Superseded by newer keystroke.
            }
        });
    }

    private void StartProcessAndRenderAsync(string query, bool isInitial)
    {
        EnsureProcessHost();
        var processHost = _processHost!;
        var token = _screenCts!.Token;
        var seq = Interlocked.Increment(ref _renderSequence);

        _ = Task.Run(async () =>
        {
            try
            {
                var tree = await processHost.RenderAsync(_command.Name, query, _initialArguments, token).ConfigureAwait(false);
                if (token.IsCancellationRequested || seq != Interlocked.Read(ref _renderSequence)) return;

                Dispatcher.UIThread.Post(() =>
                {
                    if (!_initialized || seq != Interlocked.Read(ref _renderSequence)) return;
                    _loading = false;
                    _error = null;
                    ApplyViewTree(tree, preserveSelection: !isInitial);
                });
            }
            catch (OperationCanceledException)
            {
                // Screen deactivated or superseded.
            }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested || seq != Interlocked.Read(ref _renderSequence)) return;
                Log.Write($"ext[{_extension.Manifest.Id}] render failed: {ex.Message}");
                Dispatcher.UIThread.Post(() =>
                {
                    if (!_initialized || seq != Interlocked.Read(ref _renderSequence)) return;
                    _loading = false;
                    _error = ex.Message;
                    _customBody = null;
                    Rows = BuildListRows();
                    RowsChanged?.Invoke();
                    _host.RequestCustomBodyRefresh();
                });
            }
        });
    }

    private void InvokeExtensionAction(ExtAction action, string? itemId, IReadOnlyDictionary<string, string>? formValues)
    {
        if (_actionBusy) return;
        EnsureProcessHost();
        var processHost = _processHost!;
        var token = _screenCts!.Token;
        _actionBusy = true;

        _ = Task.Run(async () =>
        {
            try
            {
                var outcome = await processHost.InvokeActionAsync(
                    _command.Name,
                    action.Id,
                    itemId: itemId,
                    formValues: formValues,
                    query: _query,
                    ct: token).ConfigureAwait(false);

                if (token.IsCancellationRequested) return;

                Dispatcher.UIThread.Post(() =>
                {
                    _actionBusy = false;
                    if (!_initialized) return;

                    if (!string.IsNullOrWhiteSpace(outcome.Message))
                    {
                        _host.ShowNotice(outcome.Message);
                    }

                    if (outcome.UpdatedView is { } nextTree)
                    {
                        _error = null;
                        ApplyViewTree(nextTree, preserveSelection: false);
                    }

                    if (outcome.ClosePalette)
                    {
                        _host.Dismiss();
                    }
                    else if (outcome.PopScreen)
                    {
                        _host.PopScreen();
                    }
                });
            }
            catch (OperationCanceledException)
            {
                Dispatcher.UIThread.Post(() => _actionBusy = false);
            }
            catch (Exception ex)
            {
                Log.Write($"ext[{_extension.Manifest.Id}] action '{action.Id}' failed: {ex.Message}");
                Dispatcher.UIThread.Post(() =>
                {
                    _actionBusy = false;
                    if (!_initialized) return;
                    _host.ShowNotice(ex.Message, isError: true);
                });
            }
        });
    }

    // MARK: - View Tree Rendering

    private void ApplyViewTree(ExtViewTree tree, bool preserveSelection)
    {
        var previousKind = _tree?.Kind;
        _tree = tree;

        if (tree.Kind == ExtViewKind.List)
        {
            _customBody = null;
            _formValueReaders.Clear();
            _gridItems = [];
            _gridTileBorders.Clear();
            Rows = BuildListRows();
        }
        else
        {
            Rows = [];
            RebuildCustomBody(_host.CurrentTheme, preserveGridSelection: preserveSelection && previousKind == ExtViewKind.Grid);
        }

        RowsChanged?.Invoke();
        _host.RequestCustomBodyRefresh();
        if (tree.Kind is ExtViewKind.List or ExtViewKind.Grid && previousKind != tree.Kind)
        {
            _host.FocusSearchInput();
        }
    }

    private List<Row> BuildListRows()
    {
        if (_error is not null)
        {
            return
            [
                new MessageRow(
                    $"{_extension.Manifest.Name}: {_error}",
                    L.T("Retry", "重试"),
                    RefreshView),
            ];
        }

        if (_loading && _tree is null)
        {
            return
            [
                new MessageRow(
                    L.T($"Running {_extension.Manifest.Name} — {_command.Title}…", $"正在运行 {_extension.Manifest.Name} — {_command.Title}…"),
                    null,
                    null),
            ];
        }

        if (_tree is null || _tree.Kind != ExtViewKind.List) return [];

        var matched = _tree.SearchItems(_query, _core.Settings.SearchSensitivity, limit: 150);
        if (matched.Count == 0)
        {
            if (string.IsNullOrWhiteSpace(_query))
            {
                return
                [
                    new MessageRow(
                        L.T("Extension returned no items.", "插件未返回任何列表项。"),
                        L.T("Refresh", "刷新"),
                        RefreshView),
                ];
            }
            return [];
        }

        var title = !string.IsNullOrWhiteSpace(_tree.Title) ? _tree.Title! : _command.Title;
        var rows = new List<Row>(matched.Count + 1)
        {
            new HeaderRow(title, IsFirst: true),
        };

        for (var i = 0; i < matched.Count; i++)
        {
            var item = matched[i];
            rows.Add(new CustomRow(
                Id: "ext-item:" + item.Id,
                Title: item.Title,
                Subtitle: item.Subtitle,
                Trailing: item.Accessory,
                Glyph: ResolveRowGlyph(item.Glyph),
                Tint: ItemTints[Math.Abs(StringComparer.Ordinal.GetHashCode(item.Id)) % ItemTints.Length],
                Tag: item));
        }

        return rows;
    }

    private void RebuildCustomBody(PaletteTheme theme, bool preserveGridSelection)
    {
        if (_tree is null)
        {
            _customBody = null;
            return;
        }

        _customBody = _tree.Kind switch
        {
            ExtViewKind.Detail => BuildDetailBody(_tree, theme),
            ExtViewKind.Form => BuildFormBody(_tree, theme),
            ExtViewKind.Grid => BuildGridBody(_tree, theme, preserveGridSelection),
            _ => null,
        };
    }

    private Control BuildDetailBody(ExtViewTree tree, PaletteTheme theme)
    {
        var stack = new StackPanel { Spacing = 12 };

        // Header
        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tile = new IconTile { Width = 34, Height = 34, CornerRadius = new CornerRadius(9) };
        tile.Bind("\uEA86", IconTint.Indigo);
        header.Children.Add(tile);

        var titleStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = !string.IsNullOrWhiteSpace(tree.Title) ? tree.Title : _command.Title,
            FontSize = 16.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = $"{_extension.Manifest.Name} · v{_extension.Manifest.Version}",
            FontSize = 11.5,
            Foreground = theme.TextSecondary,
        });
        Grid.SetColumn(titleStack, 1);
        header.Children.Add(titleStack);

        if (tree.Actions.Count > 0)
        {
            var actionStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            foreach (var action in tree.Actions.Take(2))
            {
                var captured = action;
                var btn = MakeActionButton(captured.Title, isPrimary: ReferenceEquals(captured, tree.Actions[0]), theme,
                    () => InvokeExtensionAction(captured, itemId: null, formValues: null));
                actionStrip.Children.Add(btn);
            }
            Grid.SetColumn(actionStrip, 2);
            header.Children.Add(actionStrip);
        }

        stack.Children.Add(header);

        // Rendered Markdown body card
        var md = string.IsNullOrWhiteSpace(tree.DetailMarkdown)
            ? L.T("_No content returned._", "_插件未返回详情内容。_")
            : tree.DetailMarkdown;

        stack.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16, 14),
            Child = NoteMarkdownRenderer.Build(md, theme, compact: false),
        });

        return new ScrollViewer
        {
            Focusable = false,
            Padding = new Thickness(20, 8, 20, 14),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = stack,
        };
    }

    private Control BuildFormBody(ExtViewTree tree, PaletteTheme theme)
    {
        _formValueReaders.Clear();
        var form = new StackPanel { Spacing = 12 };

        // Header
        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var tile = new IconTile { Width = 34, Height = 34, CornerRadius = new CornerRadius(9) };
        tile.Bind("\uE70F", IconTint.Blue);
        header.Children.Add(tile);

        var headStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        headStack.Children.Add(new TextBlock
        {
            Text = !string.IsNullOrWhiteSpace(tree.Title) ? tree.Title : _command.Title,
            FontSize = 16.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextPrimary,
        });
        headStack.Children.Add(new TextBlock
        {
            Text = _extension.Manifest.Name,
            FontSize = 11.5,
            Foreground = theme.TextSecondary,
        });
        Grid.SetColumn(headStack, 1);
        header.Children.Add(headStack);
        form.Children.Add(header);

        if (!string.IsNullOrWhiteSpace(tree.DetailMarkdown))
        {
            form.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = theme.CardFill,
                BorderBrush = theme.CardStroke,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 9),
                Child = NoteMarkdownRenderer.Build(tree.DetailMarkdown, theme, compact: true),
            });
        }

        // Dynamic fields
        foreach (var field in tree.Fields)
        {
            var kind = field.Kind.Trim().ToLowerInvariant();
            if (kind is "separator" or "divider")
            {
                form.Children.Add(new Rectangle { Height = 1, Fill = theme.Separator, Margin = new Thickness(0, 2) });
                continue;
            }

            if (kind is "description" or "info" or "label")
            {
                form.Children.Add(new TextBlock
                {
                    Text = field.DefaultValue ?? field.Label,
                    FontSize = 12.5,
                    Foreground = theme.TextSecondary,
                    TextWrapping = TextWrapping.Wrap,
                });
                continue;
            }

            if (kind is "checkbox" or "toggle" or "bool" or "boolean")
            {
                var initial = string.Equals(field.DefaultValue, "true", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(field.DefaultValue, "1", StringComparison.Ordinal)
                    || string.Equals(field.DefaultValue, "yes", StringComparison.OrdinalIgnoreCase);

                var cb = new CheckBox
                {
                    Content = field.Label,
                    IsChecked = initial,
                    FontSize = 13,
                    Foreground = theme.TextPrimary,
                };
                _formValueReaders[field.Id] = () => cb.IsChecked == true ? "true" : "false";
                form.Children.Add(cb);
                continue;
            }

            var fieldSection = new StackPanel { Spacing = 5 };
            fieldSection.Children.Add(new TextBlock
            {
                Text = field.Label,
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                Foreground = theme.TextSecondary,
            });

            if (kind is "dropdown" or "select" or "picker")
            {
                var options = field.Options is { Count: > 0 } ? field.Options.ToList() : [];
                var combo = new ComboBox
                {
                    ItemsSource = options,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    FontSize = 13,
                    Foreground = theme.TextPrimary,
                    Background = theme.ControlSurface,
                    BorderBrush = theme.CardStroke,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9),
                };

                var matchIdx = !string.IsNullOrWhiteSpace(field.DefaultValue)
                    ? options.FindIndex(o => string.Equals(o, field.DefaultValue, StringComparison.OrdinalIgnoreCase))
                    : -1;
                if (matchIdx >= 0) combo.SelectedIndex = matchIdx;
                else if (options.Count > 0) combo.SelectedIndex = 0;

                _formValueReaders[field.Id] = () => combo.SelectedItem?.ToString() ?? string.Empty;
                fieldSection.Children.Add(combo);
            }
            else
            {
                var isMultiline = kind is "textarea" or "multiline" or "markdown";
                var isPassword = kind is "password" or "secret";
                var box = new TextBox
                {
                    Text = field.DefaultValue ?? string.Empty,
                    PlaceholderText = field.Placeholder,
                    PasswordChar = isPassword ? '•' : default,
                    AcceptsReturn = isMultiline,
                    TextWrapping = isMultiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
                    MinHeight = isMultiline ? 78 : 20,
                    FontSize = 13.5,
                    Foreground = theme.TextPrimary,
                    CaretBrush = theme.TextPrimary,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(0),
                    VerticalContentAlignment = isMultiline ? VerticalAlignment.Top : VerticalAlignment.Center,
                    Classes = { "palette-search" },
                };

                _formValueReaders[field.Id] = () => box.Text ?? string.Empty;

                fieldSection.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(10),
                    Background = theme.ControlSurface,
                    BorderBrush = theme.CardStroke,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(10, isMultiline ? 8 : 6),
                    Child = box,
                });
            }

            form.Children.Add(fieldSection);
        }

        // Action bar
        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 4, 0, 0),
        };

        var actions = tree.Actions.Count > 0
            ? tree.Actions
            : [new ExtAction("submit", L.T("Submit", "提交"), "\uE73E", null)];

        for (var i = actions.Count - 1; i >= 0; i--)
        {
            var captured = actions[i];
            footer.Children.Add(MakeActionButton(
                captured.Title,
                isPrimary: i == 0,
                theme,
                () => InvokeExtensionAction(captured, itemId: null, formValues: CollectFormValues())));
        }
        form.Children.Add(footer);

        return new ScrollViewer
        {
            Focusable = false,
            Padding = new Thickness(22, 8, 22, 16),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = form,
        };
    }

    private Control BuildGridBody(ExtViewTree tree, PaletteTheme theme, bool preserveSelection)
    {
        var prevSelectedId = preserveSelection ? SelectedGridItem?.Id : null;
        var filtered = tree.SearchItems(_query, _core.Settings.SearchSensitivity, limit: 120);
        _gridItems = filtered;
        _gridTileBorders.Clear();

        if (_gridItems.Count == 0)
        {
            _gridSelectedIndex = -1;
        }
        else if (prevSelectedId is not null)
        {
            var idx = -1;
            for (var i = 0; i < _gridItems.Count; i++)
            {
                if (string.Equals(_gridItems[i].Id, prevSelectedId, StringComparison.Ordinal))
                {
                    idx = i;
                    break;
                }
            }
            _gridSelectedIndex = idx >= 0 ? idx : 0;
        }
        else
        {
            _gridSelectedIndex = 0;
        }

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        if (_gridItems.Count == 0)
        {
            root.Children.Add(new TextBlock
            {
                Text = L.T("No matching grid items", "未找到匹配的网格项"),
                FontSize = 13.5,
                Foreground = theme.TextSecondary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        else
        {
            var grid = new Grid { ColumnSpacing = 10, RowSpacing = 10 };
            for (var c = 0; c < GridColumns; c++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }
            var rowCount = (_gridItems.Count + GridColumns - 1) / GridColumns;
            for (var r = 0; r < rowCount; r++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }

            for (var i = 0; i < _gridItems.Count; i++)
            {
                var item = _gridItems[i];
                var capturedIndex = i;
                var isSelected = i == _gridSelectedIndex;

                var tileContent = new StackPanel
                {
                    Spacing = 6,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };

                var glyphStr = string.IsNullOrWhiteSpace(item.Glyph) ? "\uEA86" : item.Glyph!;
                if (IsFluentGlyph(glyphStr))
                {
                    var iconTile = new IconTile { Width = 38, Height = 38, CornerRadius = new CornerRadius(10), HorizontalAlignment = HorizontalAlignment.Center };
                    iconTile.Bind(glyphStr, ItemTints[i % ItemTints.Length]);
                    tileContent.Children.Add(iconTile);
                }
                else
                {
                    tileContent.Children.Add(new TextBlock
                    {
                        Text = glyphStr,
                        FontFamily = EmojiFont,
                        FontSize = 26,
                        HorizontalAlignment = HorizontalAlignment.Center,
                    });
                }

                tileContent.Children.Add(new TextBlock
                {
                    Text = item.Title,
                    FontSize = 12.5,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = theme.TextPrimary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextAlignment = TextAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxLines = 1,
                });

                if (!string.IsNullOrWhiteSpace(item.Subtitle ?? item.Accessory))
                {
                    tileContent.Children.Add(new TextBlock
                    {
                        Text = item.Subtitle ?? item.Accessory,
                        FontSize = 11,
                        Foreground = theme.TextSecondary,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        TextAlignment = TextAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxLines = 1,
                    });
                }

                var card = new Border
                {
                    Height = 104,
                    Padding = new Thickness(10, 10),
                    CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
                    Background = isSelected ? theme.Selection : theme.CardFill,
                    BorderBrush = isSelected ? theme.SelectionStroke : theme.CardStroke,
                    BorderThickness = new Thickness(1),
                    Cursor = new Cursor(StandardCursorType.Hand),
                    Child = tileContent,
                };

                card.PointerPressed += (_, e) =>
                {
                    var props = e.GetCurrentPoint(card).Properties;
                    if (!props.IsLeftButtonPressed) return;
                    e.Handled = true;
                    SelectGridIndex(capturedIndex);
                    if (e.ClickCount >= 2)
                    {
                        ActivateCustomPrimary();
                    }
                };

                Grid.SetRow(card, i / GridColumns);
                Grid.SetColumn(card, i % GridColumns);
                grid.Children.Add(card);
                _gridTileBorders.Add(card);
            }

            root.Children.Add(new ScrollViewer
            {
                Focusable = false,
                Padding = new Thickness(16, 6, 16, 10),
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                Content = grid,
            });
        }

        // Bottom detail strip
        var detailRow = new Grid { ColumnSpacing = 12 };
        detailRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        detailRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftInfo = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        _gridDetailTitle = new TextBlock { FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = theme.TextPrimary, TextTrimming = TextTrimming.CharacterEllipsis };
        _gridDetailSubtitle = new TextBlock { FontSize = 11.5, Foreground = theme.TextSecondary, TextTrimming = TextTrimming.CharacterEllipsis };
        leftInfo.Children.Add(_gridDetailTitle);
        leftInfo.Children.Add(_gridDetailSubtitle);
        detailRow.Children.Add(leftInfo);

        _gridDetailHint = new TextBlock
        {
            FontSize = 11.5,
            Foreground = theme.TextTertiary,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(_gridDetailHint, 1);
        detailRow.Children.Add(_gridDetailHint);

        var detailStrip = new Border
        {
            Padding = new Thickness(16, 7, 16, 7),
            BorderThickness = new Thickness(0, 1, 0, 0),
            BorderBrush = theme.Separator,
            Child = detailRow,
        };
        Grid.SetRow(detailStrip, 1);
        root.Children.Add(detailStrip);

        UpdateGridDetailStrip();
        return root;
    }

    private ExtListItem? SelectedGridItem =>
        _gridSelectedIndex >= 0 && _gridSelectedIndex < _gridItems.Count
            ? _gridItems[_gridSelectedIndex]
            : null;

    private void MoveGridSelection(int delta)
    {
        if (_gridItems.Count == 0) return;
        var next = Math.Clamp((_gridSelectedIndex < 0 ? 0 : _gridSelectedIndex) + delta, 0, _gridItems.Count - 1);
        SelectGridIndex(next);
    }

    private void SelectGridIndex(int index)
    {
        if (index < 0 || index >= _gridItems.Count || index == _gridSelectedIndex) return;
        var theme = _host.CurrentTheme;
        if (_gridSelectedIndex >= 0 && _gridSelectedIndex < _gridTileBorders.Count)
        {
            _gridTileBorders[_gridSelectedIndex].Background = theme.CardFill;
            _gridTileBorders[_gridSelectedIndex].BorderBrush = theme.CardStroke;
        }
        _gridSelectedIndex = index;
        if (_gridSelectedIndex < _gridTileBorders.Count)
        {
            _gridTileBorders[_gridSelectedIndex].Background = theme.Selection;
            _gridTileBorders[_gridSelectedIndex].BorderBrush = theme.SelectionStroke;
            _gridTileBorders[_gridSelectedIndex].BringIntoView();
        }
        UpdateGridDetailStrip();
        _host.RequestCustomBodyRefresh();
    }

    private void UpdateGridDetailStrip()
    {
        if (_gridDetailTitle is null || _gridDetailSubtitle is null || _gridDetailHint is null) return;
        var selected = SelectedGridItem;
        if (selected is null)
        {
            _gridDetailTitle.Text = !string.IsNullOrWhiteSpace(_tree?.Title) ? _tree!.Title! : _command.Title;
            _gridDetailSubtitle.Text = _extension.Manifest.Name;
            _gridDetailHint.Text = string.Empty;
            return;
        }

        _gridDetailTitle.Text = selected.Title;
        _gridDetailSubtitle.Text = selected.Subtitle ?? selected.Accessory ?? _extension.Manifest.Name;
        var primary = ResolvePrimaryAction(selected);
        _gridDetailHint.Text = primary is not null ? $"{primary.Title} ↵" : string.Empty;
    }

    // MARK: - Helpers

    private Dictionary<string, string> CollectFormValues()
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (id, reader) in _formValueReaders)
        {
            values[id] = reader();
        }
        return values;
    }

    private string? ResolveCustomPrimaryTitle()
    {
        if (_tree is null) return null;
        return _tree.Kind switch
        {
            ExtViewKind.Form => _tree.Actions.FirstOrDefault()?.Title ?? L.T("Submit", "提交"),
            ExtViewKind.Detail => _tree.Actions.FirstOrDefault()?.Title ?? L.T("Copy Markdown", "复制 Markdown"),
            ExtViewKind.Grid => SelectedGridItem is { } item
                ? ResolvePrimaryAction(item)?.Title ?? L.RunCommand
                : null,
            _ => null,
        };
    }

    private ExtAction? ResolvePrimaryAction(ExtListItem item) =>
        item.Actions.FirstOrDefault() ?? _tree?.Actions.FirstOrDefault();

    private static List<ExtAction> CombineActions(IReadOnlyList<ExtAction> itemActions, IReadOnlyList<ExtAction>? treeActions)
    {
        var list = new List<ExtAction>(itemActions.Count + (treeActions?.Count ?? 0));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in itemActions)
        {
            if (seen.Add(a.Id)) list.Add(a);
        }
        if (treeActions is not null)
        {
            foreach (var a in treeActions)
            {
                if (seen.Add(a.Id)) list.Add(a);
            }
        }
        return list;
    }

    private static bool HasDetailMarkdown(ExtViewTree tree) =>
        !string.IsNullOrWhiteSpace(tree.DetailMarkdown)
        || tree.Items.Any(i => !string.IsNullOrWhiteSpace(i.DetailMarkdown));

    private static bool IsFluentGlyph(string text) =>
        text.Length == 1 && text[0] is >= '\uE000' and <= '\uF8FF';

    private static string ResolveRowGlyph(string? glyph) =>
        !string.IsNullOrWhiteSpace(glyph) ? glyph.Trim() : "\uEA86";

    private static string NormalizeMenuGlyph(string? glyph) =>
        !string.IsNullOrWhiteSpace(glyph) && IsFluentGlyph(glyph.Trim()) ? glyph.Trim() : "\uE768";

    private static Chord? ParseShortcut(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var parts = raw.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return null;

        bool ctrl = false, shift = false, alt = false;
        VirtualKey? key = null;

        foreach (var part in parts)
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl" or "control": ctrl = true; break;
                case "shift": shift = true; break;
                case "alt" or "option": alt = true; break;
                case "enter" or "return": key = VirtualKey.Enter; break;
                case "del" or "delete": key = VirtualKey.Delete; break;
                case "back" or "backspace": key = VirtualKey.Back; break;
                case "space": key = VirtualKey.Space; break;
                case "tab": key = VirtualKey.Tab; break;
                case "esc" or "escape": key = VirtualKey.Escape; break;
                default:
                    if (part.Length == 1)
                    {
                        var ch = char.ToUpperInvariant(part[0]);
                        if (ch is >= 'A' and <= 'Z') key = (VirtualKey)((int)VirtualKey.A + (ch - 'A'));
                        else if (ch is >= '0' and <= '9') key = (VirtualKey)((int)VirtualKey.Number0 + (ch - '0'));
                    }
                    break;
            }
        }

        return key is { } vk ? new Chord(vk, Control: ctrl, Shift: shift, Alt: alt) : null;
    }

    private static Border MakePill(string text, PaletteTheme theme) => new()
    {
        Background = theme.ControlSurface,
        BorderBrush = theme.CardStroke,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(7),
        Padding = new Thickness(7, 2),
        Child = new TextBlock
        {
            Text = text,
            FontSize = 11,
            FontWeight = FontWeight.Medium,
            Foreground = theme.TextSecondary,
        },
    };

    private static Button MakeActionButton(string label, bool isPrimary, PaletteTheme theme, Action onClick)
    {
        var text = new TextBlock
        {
            Text = label,
            FontSize = 12.5,
            FontWeight = isPrimary ? FontWeight.SemiBold : FontWeight.Medium,
            Foreground = isPrimary ? Brushes.White : theme.TextPrimary,
            VerticalAlignment = VerticalAlignment.Center,
        };

        IBrush bg;
        IBrush border;
        if (isPrimary)
        {
            var (top, bottom) = PaletteTheme.TileFill(IconTint.Blue);
            bg = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(top, 0), new GradientStop(bottom, 1) },
            };
            border = theme.SelectionStroke;
        }
        else
        {
            bg = theme.ControlSurface;
            border = theme.CardStroke;
        }

        var btn = new Button
        {
            Height = 30,
            Padding = new Thickness(13, 0),
            CornerRadius = new CornerRadius(9),
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = text,
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void CancelPendingWork()
    {
        try { _queryDebounceCts?.Cancel(); } catch { }
        try { _queryDebounceCts?.Dispose(); } catch { }
        _queryDebounceCts = null;

        try { _screenCts?.Cancel(); } catch { }
        try { _screenCts?.Dispose(); } catch { }
        _screenCts = null;
    }

    private void DisposeProcessHost()
    {
        var host = _processHost;
        _processHost = null;
        if (host is null) return;
        host.PermissionDenied -= OnPermissionDenied;
        try { host.Dispose(); } catch { /* best-effort */ }
    }
}
