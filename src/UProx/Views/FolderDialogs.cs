using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using UProx.Core.Models;
using UProx.Helpers;
using UProx.Services;

namespace UProx.Views;

/// <summary>Menus and dialogs of the guest folders in the tree (<see cref="GuestFolders"/>).</summary>
public static class FolderDialogs
{
    #region Menus

    private static MenuFlyoutItem Item(string text, string glyph, Func<Task> action)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
        item.Click += async (_, _) => await action();
        return item;
    }

    /// <summary>Favorites and "Move to folder" in the context menu of a guest.</summary>
    public static void AddGuestItems(IList<MenuFlyoutItemBase> items, ClusterResource r, XamlRoot root)
    {
        if (r.VmId is not { } vmid) return;
        var favorite = GuestFolders.Contains(GuestFolders.FavoritesId, vmid);
        items.Add(favorite
            ? Item(L.T("Убрать из избранного", "Remove from favorites"), "\uE8D9", () => { GuestFolders.Remove(GuestFolders.FavoritesId, vmid); return Task.CompletedTask; })
            : Item(L.T("Добавить в избранное", "Add to favorites"), "\uE734", () => { GuestFolders.Add(GuestFolders.FavoritesId, vmid); return Task.CompletedTask; }));

        var move = new MenuFlyoutSubItem { Text = L.T("Переместить в каталог", "Move to folder"), Icon = new FontIcon { Glyph = "\uE8DE" } };
        var current = GuestFolders.FolderOf(vmid);
        foreach (var id in GuestFolders.Descendants().ToList())
        {
            var folder = new ToggleMenuFlyoutItem { Text = GuestFolders.PathOf(id), IsChecked = id == current };
            folder.Click += (_, _) => GuestFolders.Add(id, vmid);
            move.Items.Add(folder);
        }
        if (move.Items.Count > 0)
        {
            var none = new ToggleMenuFlyoutItem { Text = L.T("Без каталога", "No folder"), IsChecked = current is null };
            none.Click += (_, _) =>
            {
                if (current != null) GuestFolders.Remove(current, vmid);
            };
            move.Items.Add(none);
            move.Items.Add(new MenuFlyoutSeparator());
        }
        move.Items.Add(Item(L.T("Новый каталог…", "New folder…"), "\uE8F4", async () =>
        {
            if (await CreateAsync(root, null) is { } id) GuestFolders.Add(id, vmid);
        }));
        items.Add(move);
    }

    /// <summary>Context menu of a folder, or of the datacenter when <paramref name="id"/> is null.</summary>
    public static void AddFolderItems(IList<MenuFlyoutItemBase> items, string? id, XamlRoot root)
    {
        if (id != null)
        {
            items.Add(ResourceActions.MenuHeader(GuestFolders.NameOf(id)));
            items.Add(Item(L.T("Выбрать машины…", "Choose guests…"), "\uE762", () => ChooseGuestsAsync(root, id)));
            if (id != GuestFolders.FavoritesId)
            {
                items.Add(Item(L.T("Новый каталог внутри…", "New folder inside…"), "\uE8F4", () => CreateAndOpenAsync(root, id)));
                items.Add(new MenuFlyoutSeparator());
                items.Add(MoveMenu(id));
                items.Add(Item(L.T("Переименовать…", "Rename…"), "\uE8AC", () => RenameAsync(root, id)));
                items.Add(Item(L.T("Удалить каталог…", "Remove folder…"), "\uE74D", () => DeleteAsync(root, id)));
            }
            return;
        }
        items.Add(Item(L.T("Новый каталог…", "New folder…"), "\uE8F4", () => CreateAndOpenAsync(root, null)));
    }

    private static MenuFlyoutSubItem MoveMenu(string id)
    {
        var move = new MenuFlyoutSubItem { Text = L.T("Переместить в каталог", "Move to folder"), Icon = new FontIcon { Glyph = "\uE8DE" } };
        var current = GuestFolders.ParentOf(id);
        var inside = GuestFolders.Descendants(id).Append(id).ToHashSet();
        foreach (var target in GuestFolders.Descendants().Where(t => !inside.Contains(t)).ToList())
        {
            var folder = new ToggleMenuFlyoutItem { Text = GuestFolders.PathOf(target), IsChecked = target == current };
            folder.Click += (_, _) => GuestFolders.Move(id, target);
            move.Items.Add(folder);
        }
        if (move.Items.Count > 0) move.Items.Add(new MenuFlyoutSeparator());
        var top = new ToggleMenuFlyoutItem { Text = L.T("Верхний уровень", "Top level"), IsChecked = current is null };
        top.Click += (_, _) => GuestFolders.Move(id, null);
        move.Items.Add(top);
        return move;
    }

    #endregion

    /// <summary>Asks for a name and creates a folder inside another one (null: at the top); returns its id, or null when cancelled.</summary>
    public static async Task<string?> CreateAsync(XamlRoot root, string? parentId)
        => await AskNameAsync(root,
            parentId is null ? L.T("Новый каталог", "New folder") : L.T($"Новый каталог в «{GuestFolders.NameOf(parentId)}»", $"New folder in \"{GuestFolders.NameOf(parentId)}\""),
            L.T("Создать", "Create"), parentId, null) is { } name
            ? GuestFolders.Create(name, parentId)
            : null;

    public static async Task CreateAndOpenAsync(XamlRoot root, string? parentId)
    {
        if (await CreateAsync(root, parentId) is { } id) Pages.ShellPage.Current?.SelectResource(id);
    }

    public static async Task RenameAsync(XamlRoot root, string id)
    {
        if (await AskNameAsync(root, L.T("Переименовать каталог", "Rename folder"), L.T("Переименовать", "Rename"), GuestFolders.ParentOf(id), id) is { } name)
            GuestFolders.Rename(id, name);
    }

    public static async Task DeleteAsync(XamlRoot root, string id)
    {
        var name = GuestFolders.NameOf(id);
        var parent = GuestFolders.ParentOf(id) is { } p ? GuestFolders.NameOf(p) : null;
        if (await Dialogs.ConfirmAsync(root, L.T("Удалить каталог?", "Remove folder?"),
                parent is null
                    ? L.T($"Каталог «{name}» исчезнет из дерева. Машины из него не удаляются: они вернутся под свои узлы. Вложенные каталоги перейдут на верхний уровень.",
                        $"Folder \"{name}\" disappears from the tree. Its guests are not deleted: they go back under their nodes. Folders inside it move to the top level.")
                    : L.T($"Каталог «{name}» исчезнет из дерева. Машины из него не удаляются: они и вложенные каталоги перейдут в «{parent}».",
                        $"Folder \"{name}\" disappears from the tree. Its guests are not deleted: they and the folders inside it move to \"{parent}\"."),
                L.T("Удалить каталог", "Remove folder"), destructive: true))
            GuestFolders.Delete(id);
    }

    private static async Task<string?> AskNameAsync(XamlRoot root, string title, string button, string? parentId, string? id)
    {
        var box = new TextBox { Header = L.T("Название", "Name"), Text = id is null ? "" : GuestFolders.NameOf(id), MaxLength = 60 };
        var taken = new TextBlock
        {
            Text = L.T("Каталог с таким названием здесь уже есть.", "There is already a folder with this name here."),
            Style = (Style)Application.Current.Resources["LabelTextStyle"],
            Visibility = Visibility.Collapsed,
        };
        var panel = new StackPanel { Spacing = 8, MinWidth = 360 };
        panel.Children.Add(box);
        panel.Children.Add(taken);
        var dialog = new ContentDialog
        {
            Title = title,
            Content = panel,
            PrimaryButtonText = button,
            CloseButtonText = L.T("Отмена", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        void Check()
        {
            var name = box.Text.Trim();
            var duplicate = name.Length > 0 && GuestFolders.NameTaken(name, parentId, id);
            taken.Visibility = duplicate ? Visibility.Visible : Visibility.Collapsed;
            dialog.IsPrimaryButtonEnabled = name.Length > 0 && !duplicate;
        }
        box.TextChanged += (_, _) => Check();
        box.Loaded += (_, _) => box.SelectAll();
        Check();
        return await Dialogs.ShowAsync(dialog, root) == ContentDialogResult.Primary ? box.Text.Trim() : null;
    }

    /// <summary>Checklist of all guests: fills a folder in one go.</summary>
    public static async Task ChooseGuestsAsync(XamlRoot root, string id)
    {
        if (Session.Current is not { } session) return;
        var guests = session.Resources.Where(r => r.IsGuest && r.VmId is not null).OrderBy(r => r.VmId).ToList();
        var favorites = id == GuestFolders.FavoritesId;

        var search = new AutoSuggestBox { PlaceholderText = L.T("Поиск: имя, ID, тег", "Search: name, ID, tag"), QueryIcon = new SymbolIcon(Symbol.Find) };
        var list = new StackPanel();
        var checks = new List<(ClusterResource Guest, CheckBox Box)>();
        foreach (var g in guests)
        {
            var text = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            text.Children.Add(new TextBlock { Text = ResourceActions.GuestTitle(g) });
            // Checking a guest that is in another folder moves it here.
            if (!favorites && GuestFolders.FolderOf(g.VmId) is { } other && other != id)
                text.Children.Add(new TextBlock
                {
                    Text = L.T($"сейчас в «{GuestFolders.PathOf(other)}»", $"now in \"{GuestFolders.PathOf(other)}\""),
                    Style = (Style)Application.Current.Resources["LabelTextStyle"],
                    VerticalAlignment = VerticalAlignment.Center,
                });
            var box = new CheckBox { Content = text, IsChecked = GuestFolders.Contains(id, g.VmId) };
            AutomationProperties.SetName(box, ResourceActions.GuestTitle(g));
            checks.Add((g, box));
            list.Children.Add(box);
        }
        search.TextChanged += (_, _) =>
        {
            var filter = search.Text.Trim();
            foreach (var (g, box) in checks)
                box.Visibility = ResourceActions.GuestTitle(g).Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                                 || g.Tags?.Contains(filter, StringComparison.CurrentCultureIgnoreCase) == true
                    ? Visibility.Visible
                    : Visibility.Collapsed;
        };

        var scroll = new ScrollViewer { Content = list, Height = 340, Padding = new Thickness(0, 0, 16, 0) };
        var panel = new StackPanel { Spacing = 12, Width = 440 };
        panel.Children.Add(search);
        panel.Children.Add(scroll);
        var dialog = new ContentDialog
        {
            Title = L.T($"Машины каталога «{GuestFolders.NameOf(id)}»", $"Guests in \"{GuestFolders.NameOf(id)}\""),
            Content = panel,
            PrimaryButtonText = L.T("Сохранить", "Save"),
            CloseButtonText = L.T("Отмена", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await Dialogs.ShowAsync(dialog, root) != ContentDialogResult.Primary) return;
        GuestFolders.SetGuests(id, guests.Select(g => g.VmId!.Value).ToList(),
            checks.Where(c => c.Box.IsChecked == true).Select(c => c.Guest.VmId!.Value).ToList());
    }
}
