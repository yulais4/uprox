using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using UProx.Core;
using UProx.Helpers;
using UProx.Pages;
using UProx.Services;
using UProx.ViewModels;

namespace UProx.Views;

/// <summary>Datacenter tag style (datacenter.cfg tag-style): per-tag colours, tree shape, ordering.</summary>
public static class TagStyleDialog
{
    private sealed class Row
    {
        public required string Tag;
        public Rgb Bg;
        public Rgb? Fg;
        public required Grid View;
    }

    public static async Task ShowAsync(XamlRoot root)
    {
        if (Session.Current is not { } session) return;
        if (!session.TagColorsSupported)
        {
            await Dialogs.ConfirmAsync(root, L.T("Цвета тегов", "Tag colors"),
                L.T($"Цвета тегов появились в Proxmox VE 7.3. На этом сервере версия {session.Version?.Version}: теги показываются без цвета.",
                    $"Tag colors were added in Proxmox VE 7.3. This server runs {session.Version?.Version}: tags are shown without colors."), "OK");
            return;
        }

        var style = session.TagStyle;
        var rows = new List<Row>();
        var list = new StackPanel { Spacing = 6 };

        var shape = new ComboBox { Header = L.T("Вид тегов в дереве", "Tree shape"), MinWidth = 220 };
        var shapes = new[]
        {
            ("circle", L.T("Кружки (по умолчанию)", "Circle (default)")),
            ("dense", L.T("Плотные полоски", "Dense")),
            ("full", L.T("Полные метки с текстом", "Full")),
            ("none", L.T("Не показывать", "None")),
        };
        foreach (var (_, text) in shapes) shape.Items.Add(text);
        shape.SelectedIndex = Math.Max(0, Array.FindIndex(shapes, s => s.Item1 == style.Shape));

        var ordering = new ComboBox { Header = L.T("Порядок тегов", "Ordering"), MinWidth = 220 };
        ordering.Items.Add(L.T("По алфавиту (по умолчанию)", "Alphabetical (default)"));
        ordering.Items.Add(L.T("Как в конфигурации", "As in the configuration"));
        ordering.SelectedIndex = style.Ordering == "config" ? 1 : 0;

        var caseSensitive = new CheckBox { Content = L.T("Учитывать регистр", "Case sensitive"), IsChecked = style.CaseSensitive };

        // Tags in use, for the "add" menu.
        var known = session.Resources.Where(r => r.IsGuest)
            .SelectMany(r => (r.Tags ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            .Distinct(StringComparer.Ordinal).OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList();

        void AddRow(string tag, Rgb bg, Rgb? fg)
        {
            if (rows.Any(r => r.Tag == tag)) return;
            var grid = new Grid { ColumnSpacing = 8 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var row = new Row { Tag = tag, Bg = bg, Fg = fg, View = grid };

            var preview = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 1, 8, 2), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
            var previewText = new TextBlock { Text = tag, FontSize = 12 };
            preview.Child = previewText;
            void Refresh()
            {
                preview.Background = TagChip.Brush(row.Bg);
                previewText.Foreground = TagChip.Brush(row.Fg ?? TagStyle.TextFor(row.Bg));
            }
            Refresh();

            var bgButton = ColorButton(L.T("Фон", "Background"), () => row.Bg, c => { row.Bg = c; Refresh(); }, null);
            var fgButton = ColorButton(L.T("Текст", "Text"), () => row.Fg ?? TagStyle.TextFor(row.Bg), c => { row.Fg = c; Refresh(); },
                () => { row.Fg = null; Refresh(); });
            var remove = new Button
            {
                Content = new FontIcon { Glyph = "", FontSize = 14 },
                Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
            };
            ToolTipService.SetToolTip(remove, L.T("Убрать свой цвет", "Remove override"));
            remove.Click += (_, _) =>
            {
                rows.Remove(row);
                list.Children.Remove(grid);
            };
            grid.Children.Add(preview);
            Grid.SetColumn(bgButton, 1);
            Grid.SetColumn(fgButton, 2);
            Grid.SetColumn(remove, 3);
            grid.Children.Add(bgButton);
            grid.Children.Add(fgButton);
            grid.Children.Add(remove);
            rows.Add(row);
            list.Children.Add(grid);
        }

        foreach (var (tag, c) in style.ColorMap) AddRow(tag, c.Bg, c.Fg);

        var newTag = new TextBox { PlaceholderText = L.T("Имя тега и Enter", "Tag name, then Enter"), Visibility = Visibility.Collapsed, Width = 220, HorizontalAlignment = HorizontalAlignment.Left };
        newTag.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            var t = newTag.Text.Trim();
            if (System.Text.RegularExpressions.Regex.IsMatch(t, "^[a-zA-Z0-9+_.-]+$"))
            {
                AddRow(t, TagStyle.AutoColor(t), null);
                newTag.Text = "";
                newTag.Visibility = Visibility.Collapsed;
            }
            e.Handled = true;
        };

        var add = new DropDownButton { Content = L.T("Задать цвет для тега", "Set a tag color") };
        var addMenu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
        add.Flyout = addMenu;
        addMenu.Opening += (_, _) =>
        {
            addMenu.Items.Clear();
            foreach (var tag in known.Where(t => rows.All(r => r.Tag != t)))
            {
                var item = new MenuFlyoutItem { Text = tag };
                item.Click += (_, _) => AddRow(tag, TagStyle.AutoColor(tag), null);
                addMenu.Items.Add(item);
            }
            if (addMenu.Items.Count > 0) addMenu.Items.Add(new MenuFlyoutSeparator());
            var other = new MenuFlyoutItem { Text = L.T("Другой тег…", "Other tag…") };
            other.Click += (_, _) =>
            {
                // Only one ContentDialog can be open: ask inline instead.
                newTag.Visibility = Visibility.Visible;
                newTag.Focus(FocusState.Programmatic);
            };
            addMenu.Items.Add(other);
        };
        var content = new StackPanel { Spacing = 12, MinWidth = 460 };
        content.Children.Add(new TextBlock
        {
            Text = L.T("Без своего цвета тег получает цвет, вычисленный из его названия, как в веб-интерфейсе Proxmox. Настройка общая для всего датацентра.",
                "Without an override a tag gets a color derived from its name, as in the Proxmox web UI. The setting applies to the whole datacenter."),
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["LabelTextStyle"],
        });
        content.Children.Add(FormLayout.Row(shape, ordering));
        if (SettingsService.Current.TreeTagShape != "server")
        {
            content.Children.Add(new TextBlock
            {
                Text = L.T("В этом UProx вид тегов в дереве задан в Параметрах → «Теги в дереве»; настройка здесь действует для веб-интерфейса и других клиентов.",
                    "In this UProx the tree tag shape is set in Settings → Tags in the tree; the shape here applies to the web UI and other clients."),
                TextWrapping = TextWrapping.Wrap,
                Style = (Style)Application.Current.Resources["LabelTextStyle"],
            });
        }
        content.Children.Add(caseSensitive);
        content.Children.Add(FormLayout.Section(L.T("Свои цвета", "Color overrides")));
        content.Children.Add(list);
        var addRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        addRow.Children.Add(add);
        addRow.Children.Add(newTag);
        content.Children.Add(addRow);

        var dialog = new ContentDialog
        {
            Title = L.T("Цвета тегов", "Tag colors"),
            Content = new ScrollViewer { Content = content, MaxHeight = 560 },
            PrimaryButtonText = L.T("Сохранить", "Save"),
            CloseButtonText = L.T("Отмена", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await Dialogs.ShowAsync(dialog, root) != ContentDialogResult.Primary) return;

        var result = new TagStyle
        {
            Shape = shapes[Math.Max(0, shape.SelectedIndex)].Item1,
            Ordering = ordering.SelectedIndex == 1 ? "config" : "alphabetical",
            CaseSensitive = caseSensitive.IsChecked == true,
        };
        foreach (var r in rows) result.ColorMap[r.Tag] = (r.Bg, r.Fg);
        var value = result.Format();
        try
        {
            await session.Client.PutAsync("cluster/options", value.Length == 0
                ? new[] { new KeyValuePair<string, string>("delete", "tag-style") }
                : new[] { new KeyValuePair<string, string>("tag-style", value) });
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(root, L.T("Не удалось сохранить цвета тегов", "Cannot save tag colors"), ex);
            return;
        }
        if (ShellPage.Current is { } shell) await shell.ReloadTagStyleAsync();
    }

    /// <summary>Colour swatch button with a picker flyout; <paramref name="reset"/> adds an "Automatic" item.</summary>
    private static Button ColorButton(string label, Func<Rgb> get, Action<Rgb> set, Action? reset)
    {
        var swatch = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(3), Style = (Style)Application.Current.Resources["CardFrameStyle"] };
        void Show() => swatch.Background = TagChip.Brush(get());
        Show();
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        sp.Children.Add(swatch);
        sp.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        var button = new Button { Content = sp };

        var picker = new ColorPicker
        {
            IsAlphaEnabled = false,
            IsMoreButtonVisible = false,
            IsColorSliderVisible = true,
            IsColorChannelTextInputVisible = false,
            IsHexInputVisible = true,
            ColorSpectrumShape = ColorSpectrumShape.Ring,
        };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(picker);
        if (reset != null)
        {
            var auto = new Button { Content = L.T("Автоматически (чёрный или белый)", "Automatic (black or white)") };
            panel.Children.Add(auto);
            auto.Click += (_, _) =>
            {
                reset();
                Show();
                button.Flyout?.Hide();
            };
        }
        var flyout = new Flyout { Content = panel };
        flyout.Opening += (_, _) =>
        {
            var c = get();
            picker.Color = Windows.UI.Color.FromArgb(255, c.R, c.G, c.B);
        };
        picker.ColorChanged += (_, e) =>
        {
            if (!flyout.IsOpen) return;
            set(new Rgb(e.NewColor.R, e.NewColor.G, e.NewColor.B));
            Show();
        };
        button.Flyout = flyout;
        return button;
    }
}
