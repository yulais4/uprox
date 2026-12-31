using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using UProx.Services;
using UProx.Views;

namespace UProx.Pages;

/// <summary>A folder of the tree (<see cref="GuestFolders"/>): its guests, those in inner folders included, with their state and load.</summary>
public sealed partial class FolderPage : Page
{
    private string _id = "";
    private Session? _session;

    public FolderPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _id = (string)e.Parameter;
        _session = Session.Current;
        if (_session is null) return;
        _session.ResourcesUpdated += OnChanged;
        GuestFolders.Changed += OnChanged;
        Update();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        Detach();
    }

    private void Detach()
    {
        if (_session != null) _session.ResourcesUpdated -= OnChanged;
        GuestFolders.Changed -= OnChanged;
        _session = null;
    }

    private void OnChanged(object? sender, EventArgs e)
    {
        // Logging out clears the frame without a navigation: this page must not outlive its connection.
        if (_session is null || !ReferenceEquals(_session, Session.Current)) Detach();
        else if (GuestFolders.Exists(_id)) Update();
    }

    private void Update()
    {
        var guests = _session!.Resources.Where(r => r.IsGuest && GuestFolders.ContainsDeep(_id, r.VmId)).OrderBy(r => r.VmId).ToList();
        KindIcon.Glyph = GuestFolders.GlyphOf(_id);
        TitleText.Text = GuestFolders.PathOf(_id);
        CountText.Text = L.T($"Машин: {guests.Count}, работают: {guests.Count(g => g.IsRunning)}", $"Guests: {guests.Count}, running: {guests.Count(g => g.IsRunning)}");
        NewFolderButton.Visibility = RenameButton.Visibility = DeleteButton.Visibility = _id == GuestFolders.FavoritesId ? Visibility.Collapsed : Visibility.Visible;
        TableCard.Visibility = guests.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Visibility = guests.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        Table.Show(guests);
    }

    private async void NewFolder_Click(object sender, RoutedEventArgs e) => await FolderDialogs.CreateAndOpenAsync(XamlRoot, _id);

    private async void Choose_Click(object sender, RoutedEventArgs e) => await FolderDialogs.ChooseGuestsAsync(XamlRoot, _id);

    private async void Rename_Click(object sender, RoutedEventArgs e) => await FolderDialogs.RenameAsync(XamlRoot, _id);

    private async void Delete_Click(object sender, RoutedEventArgs e) => await FolderDialogs.DeleteAsync(XamlRoot, _id);
}
