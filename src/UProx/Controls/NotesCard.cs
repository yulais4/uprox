using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using UProx.Helpers;
using UProx.Localization;

namespace UProx.Controls;

/// <summary>
/// Notes card for a summary page: shows the notes as Markdown; a click anywhere on the card opens
/// the editor (text on the left, live preview on the right).
/// </summary>
public sealed class NotesCard : UserControl
{
    private readonly ContentPresenter _body = new();
    private readonly Button _button;
    private string? _text;

    /// <summary>Saves the new text (already normalized to \n line ends; empty means "remove").</summary>
    public Func<string, Task>? Save;

    /// <summary>Editor dialog title.</summary>
    public string DialogTitle { get; set; } = L.T("Заметки", "Notes");

    public string Text => _text ?? "";

    public NotesCard()
    {
        var header = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock
        {
            Text = L.T("Заметки", "Notes"),
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
        });
        var pencil = new FontIcon { Glyph = "\uE70F", FontSize = 14, Style = MarkdownView.St("SecondaryIconStyle") };
        Grid.SetColumn(pencil, 1);
        header.Children.Add(pencil);

        var panel = new StackPanel();
        panel.Children.Add(header);
        panel.Children.Add(_body);

        // A Button gives hover/press feedback, keyboard access and UI Automation for free.
        _button = new Button { Content = panel, Style = MarkdownView.St("NotesCardButtonStyle") };
        AutomationProperties.SetAutomationId(_button, "NotesCard");
        AutomationProperties.SetName(_button, L.T("Заметки — изменить", "Notes — edit"));
        ToolTipService.SetToolTip(_button, L.T("Нажмите, чтобы изменить заметки", "Click to edit the notes"));
        _button.Click += async (_, _) => await EditAsync();
        Content = _button;
        SetText("");
        // Code colours are picked for the theme at render time: render again when it changes.
        ActualThemeChanged += (_, _) =>
        {
            if (_text is not { } t) return;
            _text = null;
            SetText(t);
        };
    }

    /// <summary>Shows the given notes; re-renders only when the text changed.</summary>
    public void SetText(string? text)
    {
        text = (text ?? "").Replace("\r\n", "\n").TrimEnd();
        if (text == _text) return;
        _text = text;
        _body.Content = text.Length > 0
            ? MarkdownView.Render(text)
            : new TextBlock { Style = MarkdownView.St("SecondaryTextStyle"), Text = L.T("Заметок нет. Нажмите, чтобы добавить.", "No notes. Click to add.") };
    }

    public void SetError(string message)
    {
        _text = null;
        _body.Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap };
    }

    private async Task EditAsync()
    {
        if (Save is null || XamlRoot is null) return;
        var box = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = (FontFamily)Application.Current.Resources["MonoFontFamily"],
            Height = 400,
        };
        // Multi-line text set before the TextBox is loaded shows only its first line: set it on Loaded.
        var initial = Text.Replace("\n", "\r");
        box.Loaded += (_, _) =>
        {
            if (box.Text.Length > 0) return;
            box.Text = initial;
            box.Select(0, 0);
        };
        AutomationProperties.SetAutomationId(box, "NotesEditor");
        AutomationProperties.SetName(box, L.T("Текст (Markdown)", "Text (Markdown)"));
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);

        var preview = new ContentPresenter();
        var previewBox = new Border
        {
            Height = 400,
            Margin = new Thickness(16, 0, 0, 0),
            Padding = new Thickness(12, 8, 0, 8),
            Style = MarkdownView.St("MdPanelStyle"),
            Child = new ScrollViewer { Content = preview, Padding = new Thickness(0, 0, 12, 0) },
        };

        void UpdatePreview()
        {
            if (previewBox.Visibility != Visibility.Visible) return;
            var t = Normalize(box.IsLoaded ? box.Text : initial);
            preview.Content = t.Trim().Length > 0
                ? MarkdownView.Render(t)
                : new TextBlock { Style = MarkdownView.St("SecondaryTextStyle"), Text = L.T("Пусто", "Empty") };
        }
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(250);
        timer.IsRepeating = false;
        // An exception in a timer callback would take the whole app down: never let one out.
        timer.Tick += (_, _) =>
        {
            try { UpdatePreview(); }
            catch (Exception ex) { UProx.Services.Log.Error("Notes preview", ex); }
        };
        box.TextChanged += (_, _) => { timer.Stop(); timer.Start(); };

        var grid = new Grid { Width = 860 };
        var previewColumn = new ColumnDefinition();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(previewColumn);
        grid.Children.Add(box);
        Grid.SetColumn(previewBox, 1);
        grid.Children.Add(previewBox);

        var cheat = CheatSheet();
        cheat.Margin = new Thickness(0, 12, 0, 0);

        // Toolbar: what the left side is, and switches for the preview and the cheat sheet.
        var previewToggle = Toggle("\uE7B3", L.T("Просмотр", "Preview"), "NotesPreviewToggle", _showPreview);
        var cheatToggle = Toggle("\uE897", L.T("Шпаргалка", "Cheat sheet"), "NotesCheatToggle", _showCheatSheet);
        void Apply()
        {
            _showPreview = previewToggle.IsChecked == true;
            _showCheatSheet = cheatToggle.IsChecked == true;
            previewBox.Visibility = _showPreview ? Visibility.Visible : Visibility.Collapsed;
            previewColumn.Width = _showPreview ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            cheat.Visibility = _showCheatSheet ? Visibility.Visible : Visibility.Collapsed;
            // Leave room for the cheat sheet so the dialog does not have to scroll.
            box.Height = previewBox.Height = _showCheatSheet ? 190 : 400;
            UpdatePreview();
        }
        Apply();
        foreach (var t in new[] { previewToggle, cheatToggle })
        {
            t.Checked += (_, _) => Apply();
            t.Unchecked += (_, _) => Apply();
        }

        var bar = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.Children.Add(new TextBlock { Text = L.T("Текст (Markdown)", "Text (Markdown)"), VerticalAlignment = VerticalAlignment.Center });
        var toggles = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        toggles.Children.Add(previewToggle);
        toggles.Children.Add(cheatToggle);
        Grid.SetColumn(toggles, 1);
        bar.Children.Add(toggles);

        var content = new StackPanel();
        content.Children.Add(bar);
        content.Children.Add(grid);
        content.Children.Add(cheat);

        var dialog = new ContentDialog
        {
            Title = DialogTitle,
            Content = content,
            PrimaryButtonText = L.T("Сохранить", "Save"),
            CloseButtonText = L.T("Отмена", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.Resources["ContentDialogMaxWidth"] = 960.0;
        dialog.Opened += (_, _) => box.Focus(FocusState.Programmatic);
        if (await Dialogs.ShowAsync(dialog, XamlRoot) != ContentDialogResult.Primary) return;

        var text = Normalize(box.Text);
        if (text.Trim() == Text.Trim()) return;
        try
        {
            await Save(text.Trim().Length == 0 ? "" : text);
            SetText(text);
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(XamlRoot, L.T("Не удалось сохранить заметки", "Cannot save the notes"), ex);
        }
    }

    // Editor layout, remembered while the app runs.
    private static bool _showPreview = true;
    private static bool _showCheatSheet;

    private static ToggleButton Toggle(string glyph, string text, string id, bool on)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        sp.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14 });
        sp.Children.Add(new TextBlock { Text = text });
        var t = new ToggleButton { Content = sp, IsChecked = on };
        AutomationProperties.SetAutomationId(t, id);
        AutomationProperties.SetName(t, text);
        return t;
    }

    /// <summary>
    /// Markdown cheat sheet as a table: "you type" | "you get", split into two halves side by side,
    /// with a header row and a line under every row.
    /// </summary>
    private static FrameworkElement CheatSheet()
    {
        (string Ru, string En)[] items =
        {
            ("# Заголовок", "# Heading"),
            ("## Подзаголовок", "## Subheading"),
            ("**жирный**", "**bold**"),
            ("*курсив*", "*italic*"),
            ("~~зачёркнутый~~", "~~strikethrough~~"),
            ("`строка кода`", "`inline code`"),
            ("```bash\necho \"блок кода\"\n```", "```bash\necho \"code block\"\n```"),
            ("[ссылка](https://pve.proxmox.com)", "[link](https://pve.proxmox.com)"),
            ("- пункт", "- item"),
            ("1. пункт", "1. item"),
            ("- [ ] задача\n- [x] готово", "- [ ] task\n- [x] done"),
            ("> цитата", "> quote"),
            ("---", "---"),
            ("| A | B |\n|---|---|\n| 1 | 2 |", "| A | B |\n|---|---|\n| 1 | 2 |"),
        };
        var res = Application.Current.Resources;
        var mono = (FontFamily)res["MonoFontFamily"];
        var half = (items.Length + 1) / 2;

        var grid = new Grid();
        foreach (var w in new[] { 1.0, 1.0, 1.0, 1.0 })
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
        for (var r = 0; r <= half; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        void Cell(UIElement child, int row, int col, bool header = false)
        {
            var cell = new Border
            {
                Padding = new Thickness(10, 6, 10, 6),
                Style = MarkdownView.St(header ? "MdHeaderCellStyle" : "MdCellStyle"),
                // Line under every row; a vertical line between the two halves.
                BorderThickness = new Thickness(col == 2 ? 1 : 0, 0, 0, row < half ? 1 : 0),
                Child = child,
            };
            if (child is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, col);
            grid.Children.Add(cell);
        }

        for (var c = 0; c < 4; c += 2)
        {
            Cell(new TextBlock { Text = L.T("Пишете", "You type"), FontWeight = FontWeights.SemiBold }, 0, c, true);
            Cell(new TextBlock { Text = L.T("Получится", "You get"), FontWeight = FontWeights.SemiBold }, 0, c + 1, true);
        }
        for (var i = 0; i < items.Length; i++)
        {
            var md = L.T(items[i].Ru, items[i].En);
            int row = i % half + 1, col = i / half * 2;
            Cell(new TextBlock { Text = md, FontFamily = mono, FontSize = 13, TextWrapping = TextWrapping.Wrap }, row, col);
            var view = (Panel)MarkdownView.Render(md);
            // Headings keep their size but lose the extra top margin, so rows stay even.
            foreach (var e in view.Children.OfType<FrameworkElement>()) e.Margin = new Thickness(0);
            Cell(view, row, col + 1);
        }
        // Empty cells of the shorter half keep the grid lines continuous.
        for (var i = items.Length; i < half * 2; i++)
        {
            int row = i % half + 1, col = i / half * 2;
            Cell(new TextBlock(), row, col);
            Cell(new TextBlock(), row, col + 1);
        }

        return new Border
        {
            Style = MarkdownView.St("MdPanelStyle"),
            Child = new ScrollViewer { MaxHeight = 380, Content = grid },
        };
    }

    private static string Normalize(string s) => s.Replace("\r\n", "\n").Replace('\r', '\n');
}
