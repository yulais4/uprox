using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UProx.Controls;
using UProx.Helpers;
using UProx.Localization;
using UProx.Services;

namespace UProx.Datacenter;

/// <summary>Datacenter notes (the "description" of /cluster/options), rendered as Markdown.</summary>
public sealed class NotesView : UserControl
{
    private readonly NotesCard _card = new()
    {
        DialogTitle = L.T("Заметки датацентра", "Datacenter notes"),
        Save = SaveAsync,
        VerticalAlignment = VerticalAlignment.Top,
    };

    public NotesView()
    {
        Content = new ScrollViewer { Content = _card };
        Loaded += async (_, _) =>
        {
            try
            {
                _card.SetText(await LoadAsync());
            }
            catch (Exception ex)
            {
                _card.SetError(Dialogs.Describe(ex));
            }
        };
    }

    public static async Task<string> LoadAsync()
    {
        if (Session.Current is not { } s) return "";
        var o = await s.Client.GetAsync<JsonElement>("cluster/options");
        return J.S(o, "description");
    }

    public static async Task SaveAsync(string text)
    {
        if (Session.Current is not { } s) return;
        await s.Client.PutAsync("cluster/options", text.Length == 0
            ? new[] { new KeyValuePair<string, string>("delete", "description") }
            : new[] { new KeyValuePair<string, string>("description", text) });
    }
}
