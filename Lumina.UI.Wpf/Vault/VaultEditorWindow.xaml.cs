using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Lumina.Domain.Enums;
using Lumina.Domain.Models;
using Lumina.Domain.Vault;
using Lumina.Services.Contracts;

namespace Lumina.UI.Wpf.Vault;

/// <summary>
/// P3-08 条目编辑窗。P5 起按类别动态渲染字段：
/// 名称、类别与收藏固定，其余字段由 <see cref="VaultCategorySchema"/> 决定，
/// 因此新增类别只需扩展 schema，不必再改本窗口。
/// 切换类别时同名键的值保留；未在新类别中出现的核心字段在保存时按原值写回，避免历史数据丢失。
/// </summary>
public partial class VaultEditorWindow : Window
{
    private const string UsernameKey = "username";
    private const string PasswordKey = "password";
    private const string UrlKey = "url";
    private const string NoteKey = "note";

    private readonly IVaultService _vault;
    private readonly ISecureClipboard _clipboard;
    private readonly long _entryId;

    private readonly Dictionary<string, string> _coreValues = new(StringComparer.Ordinal)
    {
        [UsernameKey] = string.Empty,
        [PasswordKey] = string.Empty,
        [UrlKey] = string.Empty,
        [NoteKey] = string.Empty,
    };

    private readonly Dictionary<string, string> _customValues = new(StringComparer.Ordinal);
    private readonly List<FieldRow> _rows = [];

    private static readonly VaultFieldSlot[] CoreSlots =
    [
        VaultFieldSlot.Username,
        VaultFieldSlot.Password,
        VaultFieldSlot.Url,
        VaultFieldSlot.Note,
    ];

    private bool _rebuilding;
    private bool _loading;

    public VaultEditorWindow(IVaultService vault, ISecureClipboard clipboard, long entryId = 0)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentOutOfRangeException.ThrowIfNegative(entryId);

        _vault = vault;
        _clipboard = clipboard;
        _entryId = entryId;

        InitializeComponent();

        TitleText.Text = entryId == 0 ? "新增条目" : "编辑条目";
        Title = TitleText.Text;

        BuildCategoryBox();
        BuildPicker();
        if (entryId == 0)
        {
            ShowPicker();
        }
        else
        {
            ShowForm();
        }

        Loaded += OnLoaded;
    }

    public long SavedEntryId { get; private set; }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_entryId == 0)
        {
            PickerSearchBox.Focus();
            return;
        }

        SaveButton.IsEnabled = false;
        try
        {
            var draft = await _vault.ReadDraftAsync(_entryId);
            if (draft is null)
            {
                ShowError("条目不存在或已被删除。");
                return;
            }

            _loading = true;
            try
            {
                TitleBox.Text = draft.Title;
                FavoriteBox.IsChecked = draft.Favorite;
                LoadValues(draft);
                SelectCategory(draft.Category);
                ApplyValuesToRows();
            }
            finally
            {
                _loading = false;
            }

            TitleBox.Focus();
        }
        catch (Exception exception)
        {
            ShowError($"读取条目失败：{exception.Message}");
        }
        finally
        {
            SaveButton.IsEnabled = true;
        }
    }

    private void BuildCategoryBox()
    {
        _rebuilding = true;
        try
        {
            foreach (var category in VaultCategorySchema.EntryCategories)
            {
                CategoryBox.Items.Add(new ComboBoxItem
                {
                    Content = VaultCategorySchema.DisplayName(category),
                    Tag = category,
                });
            }

            CategoryBox.SelectedIndex = 0;
        }
        finally
        {
            _rebuilding = false;
        }

        RebuildFields();
    }

    /// <summary>类别选择页：常用类别宫格 + 更多类别 + 搜索，对齐主流密码管理器的新建流程。</summary>
    private void BuildPicker()
    {
        MoreToggle.MouseEnter += (_, _) =>
            MoreToggle.SetResourceReference(Border.BorderBrushProperty, "Theme.AccentBrush");
        MoreToggle.MouseLeave += (_, _) =>
            MoreToggle.SetResourceReference(Border.BorderBrushProperty, "Theme.FieldLineBrush");

        PrimaryGrid.Children.Clear();
        foreach (var category in VaultCategorySchema.PrimaryCategories)
        {
            PrimaryGrid.Children.Add(BuildPrimaryTile(category));
        }

        MoreGrid.Children.Clear();
        foreach (var category in VaultCategorySchema.SecondaryCategories)
        {
            MoreGrid.Children.Add(BuildSecondaryTile(category));
        }

        SearchGrid.Children.Clear();
        foreach (var category in VaultCategorySchema.EntryCategories)
        {
            SearchGrid.Children.Add(BuildSecondaryTile(category));
        }
    }

    private Border BuildPrimaryTile(VaultCategory category)
    {
        var tile = CreateTile();
        tile.Height = 96;
        tile.Tag = category;

        var panel = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        panel.Children.Add(BuildCategoryIcon(category, 36));

        var label = new TextBlock
        {
            Text = VaultCategorySchema.DisplayName(category),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 8, 0, 0),
        };
        label.SetResourceReference(StyleProperty, "Theme.Text.Caption");
        panel.Children.Add(label);

        tile.Child = panel;
        WireTile(tile, category);
        return tile;
    }

    private Border BuildSecondaryTile(VaultCategory category)
    {
        var tile = CreateTile();
        tile.MinHeight = 46;
        tile.Tag = category;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = BuildCategoryIcon(category, 26);
        icon.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(icon);

        var label = new TextBlock
        {
            Text = VaultCategorySchema.DisplayName(category),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(10, 0, 6, 0),
        };
        label.SetResourceReference(StyleProperty, "Theme.Text.Caption");
        Grid.SetColumn(label, 1);
        grid.Children.Add(label);

        var plus = new TextBlock
        {
            Text = "＋",
            VerticalAlignment = VerticalAlignment.Center,
        };
        plus.SetResourceReference(StyleProperty, "Theme.Text.Tertiary");
        Grid.SetColumn(plus, 2);
        grid.Children.Add(plus);

        tile.Child = grid;
        WireTile(tile, category);
        return tile;
    }

    private static Border CreateTile()
    {
        var tile = new Border
        {
            Padding = new Thickness(10),
            Margin = new Thickness(0, 0, 8, 8),
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Focusable = true,
        };
        tile.SetResourceReference(Border.BackgroundProperty, "Theme.FieldBrush");
        tile.SetResourceReference(Border.BorderBrushProperty, "Theme.FieldLineBrush");

        tile.MouseEnter += (_, _) =>
            tile.SetResourceReference(Border.BorderBrushProperty, "Theme.AccentBrush");
        tile.MouseLeave += (_, _) =>
            tile.SetResourceReference(Border.BorderBrushProperty, "Theme.FieldLineBrush");
        return tile;
    }

    private static Border BuildCategoryIcon(VaultCategory category, double size)
    {
        var icon = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size * 0.28),
            Background = VaultCategoryVisuals.IconBackground(category),
        };
        icon.Child = new TextBlock
        {
            Text = VaultCategoryVisuals.Glyph(category),
            Foreground = VaultCategoryVisuals.IconForeground(category),
            FontSize = size * 0.44,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        return icon;
    }

    private void WireTile(Border tile, VaultCategory category)
    {
        var name = VaultCategorySchema.DisplayName(category);
        AutomationProperties.SetName(tile, $"添加{name}");
        tile.ToolTip = $"添加{name}";

        void Activate() => ShowForm(category);

        tile.MouseLeftButtonUp += (_, args) =>
        {
            args.Handled = true;
            Activate();
        };
        tile.KeyDown += (_, args) =>
        {
            if (args.Key is Key.Enter or Key.Space)
            {
                args.Handled = true;
                Activate();
            }
        };
    }

    private void ShowPicker()
    {
        PickerScroll.Visibility = Visibility.Visible;
        FormScroll.Visibility = Visibility.Collapsed;
        FooterPanel.Visibility = Visibility.Collapsed;
        BackButton.Visibility = Visibility.Collapsed;

        TitleText.Text = "新增条目";
        Title = TitleText.Text;

        PickerSearchBox.Text = string.Empty;
        PickerSearchHint.Visibility = Visibility.Visible;
        UpdatePickerFilter(string.Empty);

        MoreGrid.Visibility = Visibility.Collapsed;
        MoreToggleText.Text = "更多类别";
        MoreToggleChevron.Text = "\uE70D";

        PickerSearchBox.Focus();
    }

    private void ShowForm(VaultCategory? category = null)
    {
        PickerScroll.Visibility = Visibility.Collapsed;
        FormScroll.Visibility = Visibility.Visible;
        FooterPanel.Visibility = Visibility.Visible;
        BackButton.Visibility = _entryId == 0 ? Visibility.Visible : Visibility.Collapsed;

        TitleText.Text = _entryId == 0 ? "新增条目" : "编辑条目";
        Title = TitleText.Text;

        if (category is VaultCategory target)
        {
            SelectCategory(target);
        }

        TitleBox.Focus();
    }

    private void OnBackClick(object sender, RoutedEventArgs e) => ShowPicker();

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
        {
            return;
        }

        if (CategoryBox.IsDropDownOpen)
        {
            CategoryBox.IsDropDownOpen = false;
            e.Handled = true;
            return;
        }

        if (_entryId == 0 && FormScroll.Visibility == Visibility.Visible)
        {
            ShowPicker();
            e.Handled = true;
            return;
        }

        Close();
        e.Handled = true;
    }

    private void OnToggleMore(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;

        var expand = MoreGrid.Visibility != Visibility.Visible;
        MoreGrid.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
        MoreToggleText.Text = expand ? "显示更少" : "更多类别";
        MoreToggleChevron.Text = expand ? "\uE70E" : "\uE70D";
        AutomationProperties.SetName(MoreToggle, expand ? "收起更多类别" : "更多类别");
    }

    private void OnPickerSearchChanged(object sender, TextChangedEventArgs e)
    {
        var query = PickerSearchBox.Text.Trim();
        PickerSearchHint.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdatePickerFilter(query);
    }

    private void UpdatePickerFilter(string query)
    {
        var searching = query.Length > 0;
        PrimaryGrid.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;
        MoreSection.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;
        SearchSection.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;

        if (!searching)
        {
            return;
        }

        var any = false;
        foreach (var child in SearchGrid.Children)
        {
            if (child is not Border { Tag: VaultCategory category } tile)
            {
                continue;
            }

            var match = VaultCategorySchema.DisplayName(category)
                .Contains(query, StringComparison.OrdinalIgnoreCase);
            tile.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
            any |= match;
        }

        SearchEmptyText.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnCategoryChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_rebuilding || !IsInitialized)
        {
            return;
        }

        if (!_loading)
        {
            SyncFromRows();

            // 新建条目切换类别时不保留不再使用的核心列，避免把上一类别的内容带进新条目。
            // 编辑既有条目则保留：历史数据可能落在当前类别不展示的列里，静默清空等于丢数据。
            if (_entryId == 0)
            {
                ClearInactiveCoreValues(SelectedCategory());
            }
        }

        _rebuilding = true;
        try
        {
            RebuildFields();
        }
        finally
        {
            _rebuilding = false;
        }
    }

    private void RebuildFields()
    {
        FieldsPanel.Children.Clear();
        _rows.Clear();

        var fields = VaultCategorySchema.Fields(SelectedCategory());
        for (var index = 0; index < fields.Count; index++)
        {
            _rows.Add(BuildField(fields[index], isFirst: index == 0));
        }

        UpdateCarryHint();
    }

    /// <summary>
    /// 切换类别后明确告知数据去向：核心列的旧值会保留，专属字段则不会迁移，
    /// 避免用户误以为密码或卡号已被删除。
    /// </summary>
    private void UpdateCarryHint()
    {
        var category = SelectedCategory();
        var carriedCore = CoreSlots.Any(slot =>
            !VaultCategorySchema.UsesSlot(category, slot)
            && _coreValues[SlotKey(slot)].Length > 0);
        var droppedCustom = _customValues.Any(pair =>
            pair.Value.Length > 0
            && VaultCategorySchema.FindField(category, pair.Key) is null);

        var parts = new List<string>();
        if (carriedCore)
        {
            parts.Add("原类别未显示的字段（如密码）会保留");
        }

        if (droppedCustom)
        {
            parts.Add("原类别的专属字段（如卡号）保存后不再属于该条目");
        }

        CarryHint.Text = parts.Count == 0 ? string.Empty : string.Join("；", parts) + "。";
        CarryHint.Visibility = parts.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private FieldRow BuildField(VaultFieldDefinition definition, bool isFirst)
    {
        AddFieldHeader(definition, isFirst);

        var initial = definition.IsCustom
            ? _customValues.GetValueOrDefault(definition.Key, string.Empty)
            : _coreValues.GetValueOrDefault(SlotKey(definition.Slot), string.Empty);

        return definition.Input == VaultFieldInput.Secret
            ? BuildSecretField(definition, initial)
            : BuildTextField(definition, initial);
    }

    private void AddFieldHeader(VaultFieldDefinition definition, bool isFirst)
    {
        var header = new Grid
        {
            Margin = new Thickness(0, isFirst ? 10 : 12, 0, 4),
        };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var label = new TextBlock
        {
            Text = definition.Label,
            VerticalAlignment = VerticalAlignment.Center,
        };
        label.SetResourceReference(StyleProperty, "Theme.Text.Caption");
        header.Children.Add(label);

        if (!string.IsNullOrEmpty(definition.Placeholder))
        {
            var hint = new TextBlock
            {
                Text = definition.Placeholder,
                VerticalAlignment = VerticalAlignment.Center,
            };
            hint.SetResourceReference(StyleProperty, "Theme.Text.Tertiary");
            hint.SetResourceReference(TextBlock.FontSizeProperty, "Theme.FontSize.Caption");
            Grid.SetColumn(hint, 1);
            header.Children.Add(hint);
        }

        FieldsPanel.Children.Add(header);
    }

    private FieldRow BuildTextField(VaultFieldDefinition definition, string initial)
    {
        var multiline = definition.IsMultiline;
        var box = new TextBox
        {
            Text = initial,
            MaxLength = definition.MaxLength > 0 ? definition.MaxLength : 0,
        };
        box.SetResourceReference(StyleProperty, "Theme.Input");
        AutomationProperties.SetName(box, definition.Label);

        if (multiline)
        {
            box.AcceptsReturn = true;
            box.AcceptsTab = true;
            box.TextWrapping = TextWrapping.Wrap;
            box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            box.VerticalContentAlignment = VerticalAlignment.Top;
            box.Height = 96;
            box.Padding = new Thickness(10);
        }
        else if (!string.IsNullOrEmpty(definition.Placeholder))
        {
            box.ToolTip = definition.Placeholder;
        }

        FieldsPanel.Children.Add(box);

        return new FieldRow
        {
            Definition = definition,
            Value = () => box.Text,
            Write = value => box.Text = value,
            FocusTarget = box,
        };
    }

    private FieldRow BuildSecretField(VaultFieldDefinition definition, string initial)
    {
        var hasGenerator = definition.IsPrimaryPassword;
        var reserved = hasGenerator ? 96d : 64d;

        var container = new Grid();
        var masked = new PasswordBox
        {
            Padding = new Thickness(10, 8, reserved, 8),
        };
        masked.SetResourceReference(StyleProperty, "Theme.PasswordInput");
        AutomationProperties.SetName(masked, definition.Label);

        var plain = new TextBox
        {
            Padding = new Thickness(10, 8, reserved, 8),
            Visibility = Visibility.Collapsed,
        };
        plain.SetResourceReference(StyleProperty, "Theme.Input");
        AutomationProperties.SetName(plain, $"{definition.Label}明文");

        container.Children.Add(masked);
        container.Children.Add(plain);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };

        var toggle = new Button
        {
            Content = "显示",
            Padding = new Thickness(8, 3, 8, 3),
        };
        toggle.SetResourceReference(StyleProperty, "Theme.Button.Ghost");
        AutomationProperties.SetName(toggle, $"显示{definition.Label}");
        actions.Children.Add(toggle);

        var syncing = false;
        var value = initial;

        // 先占位，强度条创建后接管数值更新。
        Action<string>? onChanged = null;

        void Notify() => onChanged?.Invoke(value);

        void SetValue(string next)
        {
            value = next;
            syncing = true;
            try
            {
                masked.Password = next;
                plain.Text = next;
            }
            finally
            {
                syncing = false;
            }

            Notify();
        }

        masked.PasswordChanged += (_, _) =>
        {
            if (syncing)
            {
                return;
            }

            value = masked.Password;
            Notify();
        };

        plain.TextChanged += (_, _) =>
        {
            if (syncing || plain.Visibility != Visibility.Visible)
            {
                return;
            }

            value = plain.Text;
            Notify();
        };

        toggle.Click += (_, _) =>
        {
            syncing = true;
            try
            {
                if (plain.Visibility != Visibility.Visible)
                {
                    plain.Text = value;
                    plain.Visibility = Visibility.Visible;
                    masked.Visibility = Visibility.Collapsed;
                    toggle.Content = "隐藏";
                    plain.Focus();
                    plain.CaretIndex = plain.Text.Length;
                }
                else
                {
                    masked.Password = value;
                    masked.Visibility = Visibility.Visible;
                    plain.Visibility = Visibility.Collapsed;
                    toggle.Content = "显示";
                    masked.Focus();
                }
            }
            finally
            {
                syncing = false;
            }
        };

        if (hasGenerator)
        {
            var generate = new Button
            {
                Content = "生成",
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(4, 0, 0, 0),
            };
            generate.SetResourceReference(StyleProperty, "Theme.Button.Ghost");
            AutomationProperties.SetName(generate, "生成密码");
            generate.Click += (_, _) => GeneratePassword(SetValue);
            actions.Children.Add(generate);
        }

        container.Children.Add(actions);

        SetValue(initial);
        FieldsPanel.Children.Add(container);

        if (definition.IsPrimaryPassword)
        {
            var bar = new StrengthBar();
            onChanged = password => bar.Update(password);
            bar.Update(initial);
            FieldsPanel.Children.Add(bar);
        }

        return new FieldRow
        {
            Definition = definition,
            Value = () => value,
            Write = SetValue,
            FocusTarget = masked,
        };
    }

    private void GeneratePassword(Action<string> apply)
    {
        var dialog = new PasswordGeneratorWindow(_clipboard)
        {
            Owner = this,
        };

        if (dialog.ShowDialog() == true && dialog.ChosenPassword is { Length: > 0 } password)
        {
            apply(password);
        }
    }

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;
        SyncFromRows();

        var title = TitleBox.Text.Trim();
        if (title.Length == 0)
        {
            ShowError("请填写条目名称。");
            TitleBox.Focus();
            return;
        }

        var category = SelectedCategory();
        foreach (var field in VaultCategorySchema.Fields(category))
        {
            var error = VaultFieldValidator.Validate(field, ResolveValue(field));
            if (error is null)
            {
                continue;
            }

            ShowError(error);
            _rows.FirstOrDefault(row => row.Definition.Key == field.Key)?.FocusTarget?.Focus();
            return;
        }

        SaveButton.IsEnabled = false;
        try
        {
            var draft = new VaultEntryDraft
            {
                Category = category,
                Title = title,
                Username = _coreValues[UsernameKey],
                Password = _coreValues[PasswordKey],
                Url = _coreValues[UrlKey],
                Note = _coreValues[NoteKey],
                Fields = new Dictionary<string, string>(_customValues, StringComparer.Ordinal),
                Favorite = FavoriteBox.IsChecked == true,
            };

            var saved = await _vault.SaveDraftAsync(draft, _entryId);
            SavedEntryId = saved.Id;
            DialogResult = true;
        }
        catch (Exception exception)
        {
            ShowError($"保存失败：{exception.Message}");
            SaveButton.IsEnabled = true;
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;

    private void LoadValues(VaultEntryDraft draft)
    {
        _coreValues[UsernameKey] = draft.Username ?? string.Empty;
        _coreValues[PasswordKey] = draft.Password ?? string.Empty;
        _coreValues[UrlKey] = draft.Url ?? string.Empty;
        _coreValues[NoteKey] = draft.Note ?? string.Empty;

        _customValues.Clear();
        foreach (var (key, value) in draft.Fields)
        {
            _customValues[key] = value;
        }
    }

    private void ApplyValuesToRows()
    {
        foreach (var row in _rows)
        {
            row.Write(ResolveValue(row.Definition));
        }
    }

    private void SyncFromRows()
    {
        foreach (var row in _rows)
        {
            if (row.Definition.IsCustom)
            {
                _customValues[row.Definition.Key] = row.Value();
            }
            else
            {
                _coreValues[SlotKey(row.Definition.Slot)] = row.Value();
            }
        }
    }

    private void ClearInactiveCoreValues(VaultCategory category)
    {
        foreach (var slot in CoreSlots)
        {
            if (!VaultCategorySchema.UsesSlot(category, slot))
            {
                _coreValues[SlotKey(slot)] = string.Empty;
            }
        }
    }

    private string ResolveValue(VaultFieldDefinition field) => field.IsCustom
        ? _customValues.GetValueOrDefault(field.Key, string.Empty)
        : _coreValues.GetValueOrDefault(SlotKey(field.Slot), string.Empty);

    private void SelectCategory(VaultCategory category)
    {
        foreach (ComboBoxItem item in CategoryBox.Items)
        {
            if (item.Tag is VaultCategory value && value == category)
            {
                CategoryBox.SelectedItem = item;
                return;
            }
        }

        CategoryBox.SelectedIndex = 0;
    }

    private VaultCategory SelectedCategory() =>
        CategoryBox.SelectedItem is ComboBoxItem { Tag: VaultCategory category }
            ? category
            : VaultCategory.Login;

    private static string SlotKey(VaultFieldSlot slot) => slot switch
    {
        VaultFieldSlot.Username => UsernameKey,
        VaultFieldSlot.Password => PasswordKey,
        VaultFieldSlot.Url => UrlKey,
        VaultFieldSlot.Note => NoteKey,
        _ => string.Empty,
    };

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    /// <summary>一行类别字段：读取/写入当前值，并保留焦点目标用于校验失败时定位。</summary>
    private sealed class FieldRow
    {
        public required VaultFieldDefinition Definition { get; init; }

        public required Func<string> Value { get; init; }

        public required Action<string> Write { get; init; }

        public Control? FocusTarget { get; init; }
    }
}
