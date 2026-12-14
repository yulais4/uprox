using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UProx.Helpers;
using UProx.Localization;
using UProx.Services;

namespace UProx.Datacenter;

/// <summary>Datacenter notes (the "description" of /cluster/options).</summary>
public sealed class NotesView : UserControl
{
    private readonly TextBlock _text = new() { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    private string _notes = "";

    public NotesView()
    {
        var edit = new Button { Content = L.T("Изменить", "Edit") };
        edit.Click += async (_, _) => await EditAsync();
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(edit);
        panel.Children.Add(_text);
        var card = new Border { Child = new ScrollViewer { Content = panel } };
        card.Style = (Style)Application.Current.Resources["CardStyle"];
        Content = card;
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (Session.Current is not { } s) return;
        try
        {
            var o = await s.Client.GetAsync<JsonElement>("cluster/options");
            _notes = J.S(o, "description");
            _text.Text = _notes.Length > 0 ? _notes : L.T("Заметок нет.", "No notes.");
        }
        catch (Exception ex)
        {
            _text.Text = Dialogs.Describe(ex);
        }
    }

    private async Task EditAsync()
    {
        if (Session.Current is not { } s) return;
        var box = new TextBox { Text = _notes, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 320, Width = 520 };
        var dialog = new ContentDialog
        {
            Title = L.T("Заметки датацентра", "Datacenter Notes"),
            Content = box,
            PrimaryButtonText = L.T("Сохранить", "Save"),
            CloseButtonText = L.T("Отмена", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.Resources["ContentDialogMaxWidth"] = 900.0;
        if (await Dialogs.ShowAsync(dialog, XamlRoot) != ContentDialogResult.Primary) return;
        try
        {
            var text = box.Text.Replace("\r\n", "\n").Replace('\r', '\n');
            await s.Client.PutAsync("cluster/options", string.IsNullOrWhiteSpace(text)
                ? new[] { new KeyValuePair<string, string>("delete", "description") }
                : new[] { new KeyValuePair<string, string>("description", text) });
            await LoadAsync();
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(XamlRoot, L.T("Не удалось сохранить", "Save failed"), ex);
        }
    }
}
