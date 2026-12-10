using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Lumina.Domain.Enums;
using Lumina.Domain.Models;
using Lumina.Domain.Vault;
using Lumina.Services.Contracts;
using Lumina.Services.Vault;

namespace Lumina.UI.Wpf.Vault;

/// <summary>
/// P3-08 保险库三栏界面：左分类、中列表与搜索、右详情；附密码显隐、强度条、
/// 生成器入口、新增/编辑/删除与收藏。P5 起分类栏与详情字段由
/// <see cref="VaultCategorySchema"/> 驱动，新增类别不需要改本页面。
/// 锁定态仍复用 P3-07 的解锁面板。
/// </summary>
public partial class VaultView : UserControl
{
    private readonly IVaultService _vault;
    private readonly IClipboardWriter _clipboard;
    private readonly ISecureClipboard _secure;
    private readonly DispatcherTimer _searchTimer;
    private readonly DispatcherTimer _statusTimer;
    private readonly Dictionary<VaultCategory, RadioButton> _categoryButtons = [];
    private readonly List<Action> _resetSensitive = [];

    private IReadOnlyList<VaultEntry> _allEntries = [];
    private IReadOnlyList<VaultEntry> _visibleEntries = [];
    private VaultEntry? _selected;
    private VaultCategory _category = VaultCategory.All;
    private string _keyword = string.Empty;
    private bool _busy;
    private bool _suppressAutoLock;
    private bool _suppressClearClipboard;
    private bool _suppressCategory;
    private bool _suppressSearch;

    public VaultView(IVaultService vault, IClipboardWriter clipboard, ISecureClipboard secureClipboard)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(secureClipboard);

        _vault = vault;
        _clipboard = clipboard;
        _secure = secureClipboard;
        InitializeComponent();

        _searchTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(220),
        };
        _searchTimer.Tick += OnSearchTick;

        _statusTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(4),
        };
        _statusTimer.Tick += OnStatusTick;

        SetupQuestionBox.ItemsSource = new[]
        {
            "我的出生城市是？",
            "我最喜欢的一本书是？",
            "我的小学名称是？",
            "我母亲的名字是？",
            "我父亲的名字是？",
            "我最喜欢的电影是？",
            "我最好的朋友叫什么？",
            "我的第一份工作是什么？",
            "我最喜欢的城市是？",
            "我的童年昵称是？",
        };
        SetupQuestionBox.SelectedIndex = 0;

        BuildCategoryButtons();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _vault.Changed -= OnVaultChanged;
        _vault.Changed += OnVaultChanged;
        _vault.LockStateChanged -= OnVaultChanged;
        _vault.LockStateChanged += OnVaultChanged;
        _secure.Cleared -= OnSecureClipboardCleared;
        _secure.Cleared += OnSecureClipboardCleared;

        await SafeRefreshAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _vault.Changed -= OnVaultChanged;
        _vault.LockStateChanged -= OnVaultChanged;
        _secure.Cleared -= OnSecureClipboardCleared;
        _searchTimer.Stop();
        _statusTimer.Stop();
    }

    private void OnVaultChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => _ = SafeRefreshAsync()));
            return;
        }

        _ = SafeRefreshAsync();
    }

    private async Task SafeRefreshAsync()
    {
        try
        {
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            // 刷新失败不能静默：保留当前内容，同时把原因告诉用户。
            SetStatus($"刷新失败：{ex.Message}");
        }
    }

    private async Task RefreshAsync()
    {
        if (!_vault.IsConfigured)
        {
            ShowPanel(SetupScroll);
            HeaderActions.Visibility = Visibility.Collapsed;
            SummaryLine.Text = "首次使用 · 设置主密码";
            SetupError.Visibility = Visibility.Collapsed;
            SetupPasswordBox.Focus();
            return;
        }

        if (_vault.IsLocked)
        {
            _allEntries = [];
            _visibleEntries = [];
            _selected = null;
            EntryList.Children.Clear();
            ClearDetail();
            ShowPanel(LockScroll);
            HeaderActions.Visibility = Visibility.Collapsed;
            SummaryLine.Text = "本地加密 · 已锁定";
            UnlockError.Visibility = Visibility.Collapsed;
            UnlockButton.IsEnabled = true;
            UnlockPasswordBox.Focus();
            return;
        }

        ShowPanel(WorkspaceCard);
        HeaderActions.Visibility = Visibility.Visible;
        await LoadEntriesAsync(preserveSelection: _selected is not null);
    }

    private async Task LoadEntriesAsync(bool preserveSelection, long? preferId = null)
    {
        if (_vault.IsLocked)
        {
            await RefreshAsync();
            return;
        }

        var all = await _vault.ListAsync(VaultCategory.All);
        if (_vault.IsLocked)
        {
            await RefreshAsync();
            return;
        }

        _allEntries = all;
        _visibleEntries = FilterEntries(all);
        UpdateCategoryCounts();

        var targetId = preferId ?? (preserveSelection ? _selected?.Id : null);
        _selected = targetId is long id
            ? all.FirstOrDefault(entry => entry.Id == id)
            : null;
        _selected ??= _visibleEntries.FirstOrDefault();

        RenderEntryList();
        await RenderDetailAsync();
        SyncAutoLockBox();
        SyncClearClipboardBox();
        UpdateSummary();
    }

    private IReadOnlyList<VaultEntry> FilterEntries(IReadOnlyList<VaultEntry> all)
    {
        IEnumerable<VaultEntry> query = all;

        query = _category switch
        {
            VaultCategory.Favorite => query.Where(entry => entry.Favorite),
            VaultCategory.All => query,
            _ => query.Where(entry => entry.Category == _category),
        };

        if (!string.IsNullOrWhiteSpace(_keyword))
        {
            query = query.Where(entry =>
                Contains(entry.Title, _keyword)
                || Contains(entry.Username, _keyword)
                || Contains(entry.Url, _keyword));
        }

        return query.ToArray();
    }

    private void BuildCategoryButtons()
    {
        _suppressCategory = true;
        try
        {
            AddCategoryButton(VaultCategory.All);
            AddCategoryButton(VaultCategory.Favorite);

            foreach (var category in VaultCategorySchema.PrimaryCategories)
            {
                AddCategoryButton(category);
            }

            AddCategoryGroupLabel("更多类别");

            foreach (var category in VaultCategorySchema.SecondaryCategories)
            {
                AddCategoryButton(category);
            }
        }
        finally
        {
            _suppressCategory = false;
        }
    }

    private void AddCategoryButton(VaultCategory category)
    {
        var button = new RadioButton
        {
            Content = VaultCategorySchema.DisplayName(category),
            Tag = category,
            GroupName = "VaultCategory",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 0, 0, 6),
            IsChecked = category == VaultCategory.All,
        };
        button.SetResourceReference(FrameworkElement.StyleProperty, "Theme.ThemeChoice");
        AutomationProperties.SetName(
            button,
            $"分类 {VaultCategorySchema.DisplayName(category)}");
        button.Checked += OnCategoryChecked;
        CategoryPanel.Children.Add(button);
        _categoryButtons[category] = button;
    }

    private void AddCategoryGroupLabel(string text)
    {
        var label = new TextBlock
        {
            Text = text,
            Margin = new Thickness(2, 6, 0, 6),
        };
        label.SetResourceReference(FrameworkElement.StyleProperty, "Theme.Text.Tertiary");
        label.SetResourceReference(TextBlock.FontSizeProperty, "Theme.FontSize.Caption");
        CategoryPanel.Children.Add(label);
    }

    private void UpdateCategoryCounts()
    {
        foreach (var (category, button) in _categoryButtons)
        {
            var count = category switch
            {
                VaultCategory.All => _allEntries.Count,
                VaultCategory.Favorite => _allEntries.Count(entry => entry.Favorite),
                _ => _allEntries.Count(entry => entry.Category == category),
            };

            button.Content = $"{VaultCategorySchema.DisplayName(category)}  {count}";
        }
    }

    private void RenderEntryList()
    {
        EntryList.Children.Clear();
        var selectedId = _selected?.Id;

        foreach (var entry in _visibleEntries)
        {
            EntryList.Children.Add(BuildEntryRow(entry, entry.Id == selectedId));
        }
    }

    private Border BuildEntryRow(VaultEntry entry, bool isSelected)
    {
        var row = new Border
        {
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 6),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Cursor = Cursors.Hand,
        };
        row.SetResourceReference(
            Border.BackgroundProperty,
            isSelected ? "Theme.AccentSoftBrush" : "Theme.FieldBrush");
        row.SetResourceReference(
            Border.BorderBrushProperty,
            isSelected ? "Theme.AccentBrush" : "Theme.FieldLineBrush");
        AutomationProperties.SetName(row, $"条目 {entry.Title}");

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var star = new Button
        {
            Content = entry.Favorite ? "★" : "☆",
            Width = 22,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Focusable = false,
            Cursor = Cursors.Hand,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
        };
        star.SetResourceReference(
            Button.ForegroundProperty,
            entry.Favorite ? "Theme.AccentBrush" : "Theme.TextTertiaryBrush");
        AutomationProperties.SetName(
            star,
            entry.Favorite ? $"取消收藏 {entry.Title}" : $"收藏 {entry.Title}");
        star.Click += async (_, args) =>
        {
            args.Handled = true;
            await ToggleFavoriteAsync(entry);
        };
        grid.Children.Add(star);

        var avatar = new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(16),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        avatar.SetResourceReference(Border.BackgroundProperty, "Theme.AccentSoftBrush");
        var initial = new TextBlock
        {
            Text = Initial(entry.Title),
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        initial.SetResourceReference(TextBlock.ForegroundProperty, "Theme.AccentBrush");
        avatar.Child = initial;
        Grid.SetColumn(avatar, 1);
        grid.Children.Add(avatar);

        var textPanel = new StackPanel
        {
            Margin = new Thickness(8, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var title = new TextBlock
        {
            Text = entry.Title,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TextBrush");
        AutomationProperties.SetName(title, $"条目 {entry.Title}");
        var subtitle = new TextBlock
        {
            Text = EntrySubtitle(entry),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 2, 0, 0),
        };
        subtitle.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TextTertiaryBrush");
        subtitle.SetResourceReference(TextBlock.FontSizeProperty, "Theme.FontSize.Caption");
        textPanel.Children.Add(title);
        textPanel.Children.Add(subtitle);
        Grid.SetColumn(textPanel, 2);
        grid.Children.Add(textPanel);

        var category = new TextBlock
        {
            Text = VaultCategorySchema.DisplayName(entry.Category),
            VerticalAlignment = VerticalAlignment.Center,
        };
        category.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TextTertiaryBrush");
        category.SetResourceReference(TextBlock.FontSizeProperty, "Theme.FontSize.Caption");
        Grid.SetColumn(category, 3);
        grid.Children.Add(category);

        row.Child = grid;
        row.MouseLeftButtonUp += async (_, args) =>
        {
            args.Handled = true;
            await SelectEntryAsync(entry);
        };
        return row;
    }

    private async Task SelectEntryAsync(VaultEntry entry)
    {
        if (_selected?.Id == entry.Id)
        {
            return;
        }

        _selected = entry;
        RenderEntryList();
        await RenderDetailAsync();
    }

    private async Task RenderDetailAsync()
    {
        if (_selected is not { } entry)
        {
            ClearDetail();
            return;
        }

        DetailEmpty.Visibility = Visibility.Collapsed;
        DetailScroll.Visibility = Visibility.Visible;

        DetailTitle.Text = entry.Title;
        DetailCategory.Text = VaultCategorySchema.DisplayName(entry.Category)
            + (entry.Favorite ? " · 已收藏" : string.Empty);
        DetailInitial.Text = Initial(entry.Title);

        CreatedText.Text = $"创建：{FormatTime(entry.CreatedAt)}";
        UpdatedText.Text = $"更新：{FormatTime(entry.UpdatedAt)}";
        UpdateUsedText(entry);

        FavoriteButton.Content = entry.Favorite ? "★" : "☆";
        AutomationProperties.SetName(
            FavoriteButton,
            entry.Favorite ? "取消收藏" : "收藏条目");

        await RenderDetailFieldsAsync(entry);
    }

    /// <summary>
    /// 按类别 schema 渲染详情字段；schema 未覆盖的历史核心字段追加在末尾，
    /// 保证升级前保存的数据仍然可见、可复制。
    /// </summary>
    private async Task RenderDetailFieldsAsync(VaultEntry entry)
    {
        DetailFields.Children.Clear();
        _resetSensitive.Clear();

        VaultFieldSnapshot snapshot;
        string note;
        try
        {
            snapshot = await _vault.ReadFieldsForDisplayAsync(entry.Id);
            if (_selected?.Id != entry.Id)
            {
                return;
            }

            note = entry.EncryptedNote is { Length: > 0 }
                ? await _vault.RevealNoteAsync(entry.Id)
                : string.Empty;
            if (_selected?.Id != entry.Id)
            {
                return;
            }
        }
        catch (VaultLockedException)
        {
            // 自动锁定与详情加载竞争：下一次刷新会切回锁屏。
            return;
        }
        catch (Exception exception)
        {
            SetStatus($"读取条目字段失败：{exception.Message}");
            return;
        }

        var fields = VaultCategorySchema.Fields(entry.Category);
        var hasPasswordSlot = false;
        var hasNoteSlot = false;

        foreach (var field in fields)
        {
            switch (field.Slot)
            {
                case VaultFieldSlot.Username:
                    AddValueRow(field.Label, entry.Username);
                    break;
                case VaultFieldSlot.Url:
                    AddValueRow(field.Label, entry.Url);
                    break;
                case VaultFieldSlot.Password:
                    hasPasswordSlot = true;
                    AddSecretRow(
                        field.Label,
                        entry.Id,
                        () => _vault.RevealPasswordAsync(entry.Id),
                        hasValue: entry.EncryptedPassword is { Length: > 0 },
                        showStrength: true);
                    break;
                case VaultFieldSlot.Note:
                    hasNoteSlot = true;
                    AddNoteBlock(field.Label, note);
                    break;
                default:
                    if (field.IsSensitive)
                    {
                        if (field.Input == VaultFieldInput.SecretMultiline)
                        {
                            AddSecretMultilineRow(
                                field.Label,
                                entry.Id,
                                () => _vault.RevealFieldAsync(entry.Id, field.Key));
                        }
                        else
                        {
                            AddSecretRow(
                                field.Label,
                                entry.Id,
                                () => _vault.RevealFieldAsync(entry.Id, field.Key),
                                hasValue: snapshot.PresentKeys.Contains(field.Key),
                                showStrength: false);
                        }
                    }
                    else
                    {
                        AddValueRow(
                            field.Label,
                            snapshot.Values.GetValueOrDefault(field.Key),
                            field.Input);
                    }

                    break;
            }
        }

        if (!VaultCategorySchema.UsesSlot(entry.Category, VaultFieldSlot.Username))
        {
            AddValueRow(VaultCategorySchema.SlotLabel(VaultFieldSlot.Username), entry.Username);
        }

        if (!VaultCategorySchema.UsesSlot(entry.Category, VaultFieldSlot.Url))
        {
            AddValueRow(VaultCategorySchema.SlotLabel(VaultFieldSlot.Url), entry.Url);
        }

        if (!hasPasswordSlot && entry.EncryptedPassword is { Length: > 0 })
        {
            AddSecretRow(
                VaultCategorySchema.SlotLabel(VaultFieldSlot.Password),
                entry.Id,
                () => _vault.RevealPasswordAsync(entry.Id),
                hasValue: true,
                showStrength: true);
        }

        if (!hasNoteSlot)
        {
            AddNoteBlock(VaultCategorySchema.SlotLabel(VaultFieldSlot.Note), note);
        }
    }

    private void AddValueRow(
        string label,
        string? value,
        VaultFieldInput input = VaultFieldInput.Text)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        var block = new StackPanel
        {
            Margin = new Thickness(0, 14, 0, 0),
        };
        block.Children.Add(BuildValueHeader(label, value));

        if (input == VaultFieldInput.Multiline)
        {
            var border = new Border
            {
                Padding = new Thickness(10),
                Margin = new Thickness(0, 4, 0, 0),
                CornerRadius = new CornerRadius(8),
                MaxHeight = 160,
            };
            border.SetResourceReference(Border.BackgroundProperty, "Theme.FieldBrush");

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = new TextBlock
                {
                    Text = value,
                    TextWrapping = TextWrapping.Wrap,
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 13,
                },
            };

            border.Child = scroll;
            block.Children.Add(border);
        }
        else
        {
            var text = new TextBlock
            {
                Text = value,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0),
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TextBrush");
            block.Children.Add(text);
        }

        DetailFields.Children.Add(block);
    }

    /// <summary>标签 + 复制按钮：长值（SSH 公钥、助记词）也能在标题行直接复制。</summary>
    private Grid BuildValueHeader(string label, string value)
    {
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var caption = CreateCaption(label);
        caption.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(caption);

        var copy = new Button
        {
            Content = "复制",
            Padding = new Thickness(8, 2, 8, 2),
        };
        copy.SetResourceReference(FrameworkElement.StyleProperty, "Theme.Button.Ghost");
        AutomationProperties.SetName(copy, $"复制{label}");
        copy.Click += (_, _) => SetStatus(
            _clipboard.TryWritePlainText(value)
                ? $"{label}已复制到剪贴板"
                : "复制失败");
        Grid.SetColumn(copy, 1);
        header.Children.Add(copy);

        return header;
    }

    private void AddSecretRow(
        string label,
        long entryId,
        Func<Task<string>> reveal,
        bool hasValue,
        bool showStrength)
    {
        var block = new StackPanel
        {
            Margin = new Thickness(0, 14, 0, 0),
        };
        block.Children.Add(CreateCaption(label));

        var grid = new Grid
        {
            Margin = new Thickness(0, 4, 0, 0),
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var masked = hasValue ? "••••••••" : "（未设置）";
        var text = new TextBlock
        {
            Text = masked,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 15,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 12, 0),
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TextBrush");
        grid.Children.Add(text);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var eye = new Button
        {
            Content = "显示",
            Padding = new Thickness(8, 3, 8, 3),
        };
        eye.SetResourceReference(FrameworkElement.StyleProperty, "Theme.Button.Ghost");
        AutomationProperties.SetName(eye, $"显示{label}");
        actions.Children.Add(eye);

        var copy = new Button
        {
            Content = "复制",
            Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(6, 0, 0, 0),
        };
        copy.SetResourceReference(FrameworkElement.StyleProperty, "Theme.Button.Ghost");
        AutomationProperties.SetName(copy, $"复制{label}");
        actions.Children.Add(copy);

        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);

        var revealed = false;
        string? cached = null;
        var strength = showStrength ? new StrengthBar() : null;
        strength?.Update(null, hidden: hasValue);

        async Task<string> ReadAsync()
        {
            cached ??= await reveal();
            return cached;
        }

        eye.Click += async (_, _) =>
        {
            try
            {
                if (revealed)
                {
                    text.Text = masked;
                    revealed = false;
                    eye.Content = "显示";
                    AutomationProperties.SetName(eye, $"显示{label}");
                    strength?.Update(null, hidden: hasValue);
                    return;
                }

                var value = await ReadAsync();
                if (_selected?.Id != entryId)
                {
                    return;
                }

                text.Text = value.Length == 0 ? "（未设置）" : value;
                revealed = true;
                eye.Content = "隐藏";
                AutomationProperties.SetName(eye, $"隐藏{label}");
                strength?.Update(value);
                MarkSelectedUsed(entryId);
            }
            catch (Exception exception)
            {
                SetStatus($"无法显示{label}：{exception.Message}");
            }
        };

        copy.Click += async (_, _) =>
        {
            try
            {
                var value = await ReadAsync();
                if (string.IsNullOrEmpty(value))
                {
                    SetStatus($"{label}未设置");
                    return;
                }

                var result = _secure.CopySecret(value);
                if (!result.Success)
                {
                    SetStatus("复制失败，请显示后手动复制");
                    return;
                }

                SetStatus(result.AutoClear
                    ? $"{label}已复制，{result.ClearAfterSeconds} 秒后自动清除"
                    : $"{label}已复制到剪贴板");
                MarkSelectedUsed(entryId);
            }
            catch (Exception exception)
            {
                SetStatus($"复制失败：{exception.Message}");
            }
        };

        _resetSensitive.Add(() =>
        {
            text.Text = masked;
            revealed = false;
            eye.Content = "显示";
            AutomationProperties.SetName(eye, $"显示{label}");
            strength?.Update(null, hidden: hasValue);
        });

        block.Children.Add(grid);
        if (strength is not null)
        {
            block.Children.Add(strength);
        }

        DetailFields.Children.Add(block);
    }

    /// <summary>
    /// 多行敏感值（助记词、SSH 私钥）：默认只显示遮罩提示，
    /// 点「显示」后才把内容放进限高滚动区，隐藏时立即从可视化树移除。
    /// </summary>
    private void AddSecretMultilineRow(string label, long entryId, Func<Task<string>> reveal)
    {
        var block = new StackPanel
        {
            Margin = new Thickness(0, 14, 0, 0),
        };

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var caption = CreateCaption(label);
        caption.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(caption);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var eye = new Button
        {
            Content = "显示",
            Padding = new Thickness(8, 2, 8, 2),
        };
        eye.SetResourceReference(FrameworkElement.StyleProperty, "Theme.Button.Ghost");
        AutomationProperties.SetName(eye, $"显示{label}");
        actions.Children.Add(eye);

        var copy = new Button
        {
            Content = "复制",
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(6, 0, 0, 0),
        };
        copy.SetResourceReference(FrameworkElement.StyleProperty, "Theme.Button.Ghost");
        AutomationProperties.SetName(copy, $"复制{label}");
        actions.Children.Add(copy);

        Grid.SetColumn(actions, 1);
        header.Children.Add(actions);
        block.Children.Add(header);

        const string maskedText = "••••••••（已加密，点显示查看）";
        var maskedView = new TextBlock
        {
            Text = maskedText,
            TextWrapping = TextWrapping.Wrap,
        };
        maskedView.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TextTertiaryBrush");

        var border = new Border
        {
            Padding = new Thickness(10),
            Margin = new Thickness(0, 4, 0, 0),
            CornerRadius = new CornerRadius(8),
            MaxHeight = 160,
            Child = maskedView,
        };
        border.SetResourceReference(Border.BackgroundProperty, "Theme.FieldBrush");
        block.Children.Add(border);

        var revealed = false;
        string? cached = null;

        void Hide()
        {
            border.Child = maskedView;
            maskedView.Text = maskedText;
            revealed = false;
            eye.Content = "显示";
            AutomationProperties.SetName(eye, $"显示{label}");
        }

        async Task<string> ReadAsync()
        {
            cached ??= await reveal();
            return cached;
        }

        eye.Click += async (_, _) =>
        {
            try
            {
                if (revealed)
                {
                    Hide();
                    return;
                }

                var value = await ReadAsync();
                if (_selected?.Id != entryId)
                {
                    return;
                }

                if (value.Length == 0)
                {
                    maskedView.Text = "（未设置）";
                    return;
                }

                border.Child = new ScrollViewer
                {
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Content = new TextBlock
                    {
                        Text = value,
                        TextWrapping = TextWrapping.Wrap,
                        FontFamily = new FontFamily("Consolas"),
                        FontSize = 12,
                    },
                };
                revealed = true;
                eye.Content = "隐藏";
                AutomationProperties.SetName(eye, $"隐藏{label}");
                MarkSelectedUsed(entryId);
            }
            catch (Exception exception)
            {
                SetStatus($"无法显示{label}：{exception.Message}");
            }
        };

        copy.Click += async (_, _) =>
        {
            try
            {
                var value = await ReadAsync();
                if (string.IsNullOrEmpty(value))
                {
                    SetStatus($"{label}未设置");
                    return;
                }

                var result = _secure.CopySecret(value);
                SetStatus(result.Success
                    ? (result.AutoClear
                        ? $"{label}已复制，{result.ClearAfterSeconds} 秒后自动清除"
                        : $"{label}已复制到剪贴板")
                    : "复制失败，请显示后手动复制");
                MarkSelectedUsed(entryId);
            }
            catch (Exception exception)
            {
                SetStatus($"复制失败：{exception.Message}");
            }
        };

        _resetSensitive.Add(Hide);
        DetailFields.Children.Add(block);
    }

    private void AddNoteBlock(string label, string? note)
    {
        if (string.IsNullOrWhiteSpace(note))
        {
            return;
        }

        var block = new StackPanel
        {
            Margin = new Thickness(0, 14, 0, 0),
        };
        block.Children.Add(BuildValueHeader(label, note));

        var border = new Border
        {
            Padding = new Thickness(10),
            Margin = new Thickness(0, 4, 0, 0),
            CornerRadius = new CornerRadius(8),
            MaxHeight = 180,
        };
        border.SetResourceReference(Border.BackgroundProperty, "Theme.FieldBrush");
        border.Child = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new TextBlock
            {
                Text = note,
                TextWrapping = TextWrapping.Wrap,
            },
        };

        block.Children.Add(border);
        DetailFields.Children.Add(block);
    }

    private static TextBlock CreateCaption(string label)
    {
        var caption = new TextBlock
        {
            Text = label,
        };
        caption.SetResourceReference(FrameworkElement.StyleProperty, "Theme.Text.Caption");
        return caption;
    }

    private void MarkSelectedUsed(long entryId)
    {
        if (_selected is not { } current || current.Id != entryId)
        {
            return;
        }

        _selected = current with { UsedAt = DateTimeOffset.Now };
        UpdateUsedText(_selected);
    }

    /// <summary>锁定或清空选择时移除详情中的明文，避免残留在可视化树与内存引用里。</summary>
    private void ClearDetail()
    {
        foreach (var reset in _resetSensitive)
        {
            reset();
        }

        _resetSensitive.Clear();
        DetailFields.Children.Clear();

        DetailTitle.Text = string.Empty;
        DetailCategory.Text = string.Empty;
        DetailInitial.Text = string.Empty;
        CreatedText.Text = string.Empty;
        UpdatedText.Text = string.Empty;
        UsedText.Text = string.Empty;
        DetailScroll.Visibility = Visibility.Collapsed;
        DetailEmpty.Visibility = Visibility.Visible;
    }

    private void UpdateUsedText(VaultEntry entry) =>
        UsedText.Text = $"最近使用：{FormatTime(entry.UsedAt)}";

    private async void OnFavoriteClick(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } entry)
        {
            return;
        }

        try
        {
            await _vault.SetFavoriteAsync(entry.Id, !entry.Favorite);
            SetStatus(entry.Favorite ? "已取消收藏" : "已加入收藏");
        }
        catch (Exception exception)
        {
            SetStatus($"操作失败：{exception.Message}");
        }
    }

    private async Task ToggleFavoriteAsync(VaultEntry entry)
    {
        try
        {
            await _vault.SetFavoriteAsync(entry.Id, !entry.Favorite);
        }
        catch (Exception exception)
        {
            SetStatus($"操作失败：{exception.Message}");
        }
    }

    private async void OnAddClick(object sender, RoutedEventArgs e)
    {
        var dialog = new VaultEditorWindow(_vault, _secure)
        {
            Owner = Window.GetWindow(this),
        };

        if (dialog.ShowDialog() == true)
        {
            await ShowSavedEntryAsync(dialog.SavedEntryId);
            SetStatus("条目已创建");
        }
    }

    private async void OnEditClick(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } entry)
        {
            return;
        }

        var dialog = new VaultEditorWindow(_vault, _secure, entry.Id)
        {
            Owner = Window.GetWindow(this),
        };

        if (dialog.ShowDialog() == true)
        {
            await ShowSavedEntryAsync(dialog.SavedEntryId);
            SetStatus("条目已更新");
        }
    }

    private async Task ShowSavedEntryAsync(long id)
    {
        _category = VaultCategory.All;
        _keyword = string.Empty;
        SelectCategoryButton(VaultCategory.All);

        _suppressSearch = true;
        SearchBox.Text = string.Empty;
        _suppressSearch = false;

        await LoadEntriesAsync(preserveSelection: false, preferId: id);
    }

    private void SelectCategoryButton(VaultCategory category)
    {
        if (!_categoryButtons.TryGetValue(category, out var button))
        {
            return;
        }

        _suppressCategory = true;
        try
        {
            button.IsChecked = true;
        }
        finally
        {
            _suppressCategory = false;
        }
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } entry)
        {
            return;
        }

        var result = MessageBox.Show(
            Window.GetWindow(this),
            $"删除「{entry.Title}」后无法恢复。",
            "删除条目",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Warning);

        if (result != MessageBoxResult.OK)
        {
            return;
        }

        try
        {
            await _vault.DeleteEntryAsync(entry.Id);
            _selected = null;
            await LoadEntriesAsync(preserveSelection: false);
            SetStatus("条目已删除");
        }
        catch (Exception exception)
        {
            SetStatus($"删除失败：{exception.Message}");
        }
    }

    private void OnGenerateClick(object sender, RoutedEventArgs e)
    {
        var dialog = new PasswordGeneratorWindow(_secure)
        {
            Owner = Window.GetWindow(this),
        };

        if (dialog.ShowDialog() == true && dialog.ChosenPassword is { Length: > 0 } password)
        {
            var result = _secure.CopySecret(password);
            SetStatus(result.Success
                ? (result.AutoClear
                    ? $"生成的密码已复制，{result.ClearAfterSeconds} 秒后自动清除"
                    : "生成的密码已复制到剪贴板")
                : "复制失败，请手动选择密码");
        }
    }

    private async void OnCategoryChecked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _suppressCategory || sender is not RadioButton { Tag: VaultCategory category })
        {
            return;
        }

        if (_category == category)
        {
            return;
        }

        _category = category;
        await LoadEntriesAsync(preserveSelection: false);
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = string.IsNullOrEmpty(SearchBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (_suppressSearch)
        {
            return;
        }

        _searchTimer.Stop();
        _searchTimer.Start();
    }

    private async void OnSearchTick(object? sender, EventArgs e)
    {
        _searchTimer.Stop();
        _keyword = SearchBox.Text.Trim();
        await LoadEntriesAsync(preserveSelection: false);
    }

    private async void OnAutoLockChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded
            || _suppressAutoLock
            || AutoLockBox.SelectedItem is not ComboBoxItem { Tag: string tag }
            || !int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes))
        {
            return;
        }

        try
        {
            await _vault.SetAutoLockMinutesAsync(minutes);
            UpdateSummary();
            SetStatus(minutes <= 0 ? "已设为仅手动锁定" : $"闲置 {minutes} 分钟自动锁定");
        }
        catch (Exception exception)
        {
            SetStatus($"设置失败：{exception.Message}");
        }
    }

    private async void OnClearClipboardChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded
            || _suppressClearClipboard
            || ClearClipboardBox.SelectedItem is not ComboBoxItem { Tag: string tag }
            || !int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
        {
            return;
        }

        try
        {
            await _vault.SetClearClipboardSecondsAsync(seconds);
            SetStatus(seconds <= 0
                ? "复制密码后不再自动清除剪贴板"
                : $"复制密码后 {seconds} 秒自动清除剪贴板");
        }
        catch (Exception exception)
        {
            SetStatus($"设置失败：{exception.Message}");
        }
    }

    private void SyncClearClipboardBox()
    {
        var seconds = _vault.ClearClipboardSeconds;
        _suppressClearClipboard = true;
        try
        {
            foreach (ComboBoxItem item in ClearClipboardBox.Items)
            {
                if (item.Tag is string tag
                    && int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                    && value == seconds)
                {
                    ClearClipboardBox.SelectedItem = item;
                    return;
                }
            }

            ClearClipboardBox.SelectedIndex = 1;
        }
        finally
        {
            _suppressClearClipboard = false;
        }
    }

    private void OnSecureClipboardCleared(SecureClipboardClearReason reason)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnSecureClipboardCleared(reason)));
            return;
        }

        switch (reason)
        {
            case SecureClipboardClearReason.Expired:
                SetStatus("剪贴板已自动清除");
                break;
            case SecureClipboardClearReason.Locked:
                SetStatus("保险库已锁定，剪贴板已清除");
                break;
            case SecureClipboardClearReason.Unavailable:
                SetStatus("剪贴板被占用，未能自动清除，请手动覆盖");
                break;
        }
    }

    private void SyncAutoLockBox()
    {
        var minutes = _vault.AutoLockMinutes;
        _suppressAutoLock = true;
        try
        {
            foreach (ComboBoxItem item in AutoLockBox.Items)
            {
                if (item.Tag is string tag
                    && int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                    && value == minutes)
                {
                    AutoLockBox.SelectedItem = item;
                    return;
                }
            }

            AutoLockBox.SelectedIndex = 1;
        }
        finally
        {
            _suppressAutoLock = false;
        }
    }

    private void UpdateSummary()
    {
        var autoLock = _vault.AutoLockMinutes;
        var policy = autoLock <= 0 ? "仅手动锁定" : $"闲置 {autoLock} 分钟锁定";
        SummaryLine.Text = $"本地加密 · 已解锁 · {_allEntries.Count} 个条目 · {policy}";
        ListCountText.Text = string.IsNullOrWhiteSpace(_keyword)
            ? $"共 {_visibleEntries.Count} 条"
            : $"找到 {_visibleEntries.Count} 条";
    }

    /// <summary>
    /// 下拉列表是独立的 Popup 窗口，不会跟随页面内容一起滚动；页面一动就会悬在原处、
    /// 看起来「跟着页面漂」。滚动一开始就收起，保证问题下拉框始终贴着输入框。
    /// </summary>
    private void OnSetupScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (SetupQuestionBox.IsDropDownOpen)
        {
            SetupQuestionBox.IsDropDownOpen = false;
        }
    }

    private async void OnSetupClick(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        SetupError.Visibility = Visibility.Collapsed;
        var password = SetupPasswordBox.Password;
        if (password.Length < VaultService.MinimumPasswordLength)
        {
            ShowSetupError($"主密码至少需要 {VaultService.MinimumPasswordLength} 位。");
            return;
        }

        if (!string.Equals(password, SetupConfirmBox.Password, StringComparison.Ordinal))
        {
            ShowSetupError("两次输入的主密码不一致。");
            return;
        }

        var question = SetupQuestionBox.Text.Trim();
        if (question.Length == 0)
        {
            ShowSetupError("请选择或填写一个安全问题。");
            return;
        }

        var answer = SetupAnswerBox.Text.Trim();
        if (answer.Length == 0)
        {
            ShowSetupError("请填写安全答案，用于忘记主密码时找回。");
            return;
        }

        try
        {
            SetBusy(true);
            await _vault.SetupAsync(password, question, answer);
            SetupPasswordBox.Clear();
            SetupConfirmBox.Clear();
            SetupAnswerBox.Clear();
            await SafeRefreshAsync();
        }
        catch (Exception exception)
        {
            ShowSetupError(exception.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnForgotPasswordClick(object sender, RoutedEventArgs e)
    {
        var dialog = new VaultRecoveryWindow(_vault)
        {
            Owner = Window.GetWindow(this),
        };

        if (dialog.ShowDialog() == true)
        {
            await SafeRefreshAsync();
            SetStatus("主密码已重置");
        }
    }

    private void OnChangePasswordClick(object sender, RoutedEventArgs e)
    {
        var dialog = new VaultChangePasswordWindow(_vault)
        {
            Owner = Window.GetWindow(this),
        };

        if (dialog.ShowDialog() == true)
        {
            SetStatus("主密码已修改");
        }
    }

    private async void OnUnlockClick(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        UnlockError.Visibility = Visibility.Collapsed;
        try
        {
            SetBusy(true);
            var unlocked = await _vault.UnlockAsync(UnlockPasswordBox.Password);
            if (!unlocked)
            {
                ShowUnlockError("主密码不正确，请重试。");
                UnlockPasswordBox.SelectAll();
                UnlockPasswordBox.Focus();
                return;
            }

            UnlockPasswordBox.Clear();
            await SafeRefreshAsync();
        }
        catch (VaultException exception)
        {
            ShowUnlockError(exception.Message);
        }
        catch (Exception exception)
        {
            ShowUnlockError($"解锁失败：{exception.Message}");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void OnUnlockKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        OnUnlockClick(this, new RoutedEventArgs());
    }

    private void OnLockClick(object sender, RoutedEventArgs e)
    {
        ClearDetail();
        _vault.Lock();
    }

    private void ShowPanel(UIElement active)
    {
        SetupScroll.Visibility = ReferenceEquals(active, SetupScroll) ? Visibility.Visible : Visibility.Collapsed;
        LockScroll.Visibility = ReferenceEquals(active, LockScroll) ? Visibility.Visible : Visibility.Collapsed;
        WorkspaceCard.Visibility = ReferenceEquals(active, WorkspaceCard) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowSetupError(string message)
    {
        SetupError.Text = message;
        SetupError.Visibility = Visibility.Visible;
    }

    private void ShowUnlockError(string message)
    {
        UnlockError.Text = message;
        UnlockError.Visibility = Visibility.Visible;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        SetupButton.IsEnabled = !busy;
        UnlockButton.IsEnabled = !busy;
        SetupPasswordBox.IsEnabled = !busy;
        SetupConfirmBox.IsEnabled = !busy;
        UnlockPasswordBox.IsEnabled = !busy;
    }

    private void SetStatus(string message)
    {
        StatusText.Text = message;
        _statusTimer.Stop();
        _statusTimer.Start();
    }

    private void OnStatusTick(object? sender, EventArgs e)
    {
        _statusTimer.Stop();
        StatusText.Text = string.Empty;
    }

    private static string EntrySubtitle(VaultEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.Username))
        {
            return entry.Username;
        }

        return !string.IsNullOrWhiteSpace(entry.Url) ? entry.Url : "未填写";
    }

    private static string Initial(string title) =>
        string.IsNullOrWhiteSpace(title) ? "?" : title.Trim()[..1].ToUpperInvariant();

    private static string FormatTime(DateTimeOffset? value) =>
        value?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture) ?? "—";

    private static bool Contains(string? value, string needle) =>
        value is not null && value.Contains(needle, StringComparison.OrdinalIgnoreCase);
}
