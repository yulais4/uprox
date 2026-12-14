using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UProx.Core;
using UProx.Core.Models;
using UProx.Helpers;
using UProx.Services;

namespace UProx.Views;

/// <summary>Actions on guests and nodes, shared by the tree context menu and the detail pages.</summary>
public static class ResourceActions
{
    private static Session S => Session.Current!;

    public static string GuestTitle(ClusterResource r)
    {
        var kind = r.Type == "qemu" ? "VM" : "CT";
        return string.IsNullOrEmpty(r.Name) ? $"{kind} {r.VmId}" : $"{kind} {r.VmId} ({r.Name})";
    }

    #region Context menu

    public static void BuildMenu(IList<MenuFlyoutItemBase> items, ClusterResource r, XamlRoot root)
    {
        MenuFlyoutItem Item(string text, string glyph, Func<Task> action, bool enabled = true)
        {
            var mi = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled };
            mi.Click += async (_, _) => await action();
            return mi;
        }

        if (r.IsGuest && r.GuestKind is { } kind && r.VmId is { } vmid && r.Node is { } node)
        {
            if (r.Template)
            {
                items.Add(Item(L.T("Клонировать…", "Clone…"), "", () => CloneAsync(root, r)));
                items.Add(new MenuFlyoutSeparator());
                items.Add(Item(L.T("Удалить…", "Remove…"), "", () => DeleteGuestAsync(root, r)));
                return;
            }

            var running = r.IsRunning;
            items.Add(Item(L.T("Запустить", "Start"), "", () => GuestActionAsync(root, r, "start"), !running));
            items.Add(Item(L.T("Выключить", "Shutdown"), "", () => GuestActionAsync(root, r, "shutdown"), running));
            items.Add(Item(L.T("Перезагрузить", "Reboot"), "", () => GuestActionAsync(root, r, "reboot"), running));
            items.Add(Item(L.T("Остановить", "Stop"), "", () => GuestActionAsync(root, r, "stop"), running));
            if (kind == GuestKind.Qemu)
            {
                items.Add(Item(L.T("Приостановить", "Pause"), "", () => GuestActionAsync(root, r, "suspend"), running));
                items.Add(Item(L.T("Продолжить", "Resume"), "", () => GuestActionAsync(root, r, "resume"), running));
            }
            items.Add(new MenuFlyoutSeparator());
            items.Add(Item(L.T("Консоль", "Console"), "", () => { OpenGuestConsole(root, r); return Task.CompletedTask; }));
            items.Add(new MenuFlyoutSeparator());
            items.Add(Item(L.T("Клонировать…", "Clone…"), "", () => CloneAsync(root, r)));
            items.Add(Item(L.T("Мигрировать…", "Migrate…"), "", () => MigrateAsync(root, r)));
        }
        else if (r.Type == "node" && r.Node is { } nodeName)
        {
            var online = r.IsOnline;
            items.Add(Item("Shell", "", () => { OpenNodeShell(root, nodeName); return Task.CompletedTask; }, online));
            items.Add(new MenuFlyoutSeparator());
            items.Add(Item(L.T("Создать VM…", "Create VM…"), "\uE7F4", () => CreateGuestDialog.ShowAsync(root, GuestKind.Qemu, nodeName), online));
            items.Add(Item(L.T("Создать CT…", "Create CT…"), "\uE7B8", () => CreateGuestDialog.ShowAsync(root, GuestKind.Lxc, nodeName), online));
            items.Add(new MenuFlyoutSeparator());
            items.Add(Item(L.T("Запустить все VM и CT", "Start all VMs and CTs"), "", () => NodeBulkAsync(root, nodeName, "startall"), online));
            items.Add(Item(L.T("Остановить все VM и CT", "Stop all VMs and CTs"), "", () => NodeBulkAsync(root, nodeName, "stopall"), online));
            items.Add(new MenuFlyoutSeparator());
            items.Add(Item(L.T("Перезагрузить узел", "Reboot node"), "", () => NodePowerAsync(root, nodeName, "reboot"), online));
            items.Add(Item(L.T("Выключить узел", "Shutdown node"), "", () => NodePowerAsync(root, nodeName, "shutdown"), online));
        }
    }

    #endregion

    #region Guests

    public static async Task<bool> GuestActionAsync(XamlRoot root, ClusterResource r, string action)
    {
        if (r.GuestKind is not { } kind || r.VmId is not { } vmid || r.Node is not { } node) return false;
        var title = GuestTitle(r);

        var confirm = action switch
        {
            "shutdown" => (L.T("Выключить?", "Shutdown?"), L.T($"Отправить {title} команду корректного выключения?", $"Send a clean shutdown request to {title}?"), L.T("Выключить", "Shutdown"), false),
            "reboot" => (L.T("Перезагрузить?", "Reboot?"), L.T($"Перезагрузить {title}?", $"Reboot {title}?"), L.T("Перезагрузить", "Reboot"), false),
            "stop" => (L.T("Остановить?", "Stop?"), L.T($"Принудительно остановить {title}? Это как выдернуть шнур питания: несохранённые данные будут потеряны.", $"Force stop {title}? This is like pulling the power cord: unsaved data will be lost."), L.T("Остановить", "Stop"), true),
            "reset" => (L.T("Сбросить?", "Reset?"), L.T($"Выполнить аппаратный сброс {title}? Несохранённые данные будут потеряны.", $"Hard reset {title}? Unsaved data will be lost."), L.T("Сбросить", "Reset"), true),
            _ => default((string, string, string, bool)?),
        };
        if (confirm is { } c && !await Dialogs.ConfirmAsync(root, c.Item1, c.Item2, c.Item3, c.Item4))
            return false;

        try
        {
            var upid = await S.Client.GuestActionAsync(node, kind, vmid, action);
            S.NotifyTaskStarted(upid);
            return true;
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(root, L.T("Не удалось выполнить действие", "Action failed"), ex);
            return false;
        }
    }

    public static void OpenGuestConsole(XamlRoot root, ClusterResource r)
    {
        if (r.GuestKind is not { } kind || r.VmId is not { } vmid || r.Node is not { } node) return;
        if (!EnsureConsoleAvailable(root)) return;
        ConsoleWindow.Show(S.Client, GuestConsoleUri(r), GuestConsoleTitle(r));
    }

    public static Uri GuestConsoleUri(ClusterResource r)
    {
        var xterm = r.GuestKind == GuestKind.Lxc && SettingsService.Current.PreferXtermForLxc;
        return S.Client.GetConsoleUri(r.Node!, r.GuestKind, r.VmId, r.Name, xterm);
    }

    public static string GuestConsoleTitle(ClusterResource r) => $"{GuestTitle(r)} — {L.T("консоль", "console")}";

    public static Uri NodeShellUri(string node) => S.Client.GetConsoleUri(node, null, null, null, preferXterm: true);

    public static string NodeShellTitle(string node) => L.T($"Узел {node} — Shell", $"Node {node} — Shell");

    public static async Task CloneAsync(XamlRoot root, ClusterResource r)
    {
        if (r.GuestKind is not { } kind || r.VmId is not { } vmid || r.Node is not { } node) return;

        int nextId;
        try
        {
            nextId = await S.Client.GetNextIdAsync();
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(root, L.T("Не удалось получить свободный ID", "Cannot get a free ID"), ex);
            return;
        }

        var idBox = new NumberBox { Header = L.T("Новый ID", "New ID"), Value = nextId, Minimum = 100, Maximum = 999999999, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        var nameBox = new TextBox { Header = L.T("Имя", "Name"), Text = string.IsNullOrEmpty(r.Name) ? "" : r.Name + "-clone" };
        var full = new CheckBox { Content = L.T("Полное клонирование (независимая копия дисков)", "Full clone (independent copy of disks)"), IsChecked = !r.Template };
        var panel = new StackPanel { Spacing = 12, MinWidth = 360 };
        panel.Children.Add(idBox);
        panel.Children.Add(nameBox);
        panel.Children.Add(full);
        if (r.Template)
            panel.Children.Add(new TextBlock { Text = L.T("Связанный клон из шаблона создаётся быстрее и занимает меньше места, но зависит от шаблона.", "A linked clone of a template is faster and smaller, but depends on the template."), TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["LabelTextStyle"] });

        var dialog = new ContentDialog
        {
            Title = L.T($"Клонировать {GuestTitle(r)}", $"Clone {GuestTitle(r)}"),
            Content = panel,
            PrimaryButtonText = L.T("Клонировать", "Clone"),
            CloseButtonText = L.T("Отмена", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await Dialogs.ShowAsync(dialog, root) != ContentDialogResult.Primary) return;

        try
        {
            var upid = await S.Client.CloneGuestAsync(node, kind, vmid, (int)idBox.Value, nameBox.Text, full.IsChecked == true);
            S.NotifyTaskStarted(upid);
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(root, L.T("Не удалось клонировать", "Clone failed"), ex);
        }
    }

    public static async Task MigrateAsync(XamlRoot root, ClusterResource r)
    {
        if (r.GuestKind is not { } kind || r.VmId is not { } vmid || r.Node is not { } node) return;
        var targets = S.Resources.Where(x => x.Type == "node" && x.IsOnline && x.Node != node).Select(x => x.Node!).OrderBy(x => x).ToList();
        if (targets.Count == 0)
        {
            await Dialogs.ConfirmAsync(root, L.T("Миграция недоступна", "Migration unavailable"), L.T("Нет других узлов в сети, на которые можно перенести гостевую систему.", "There are no other online nodes to migrate the guest to."), "OK");
            return;
        }

        var target = new ComboBox { Header = L.T("Целевой узел", "Target node"), ItemsSource = targets, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var online = new CheckBox
        {
            Content = kind == GuestKind.Qemu ? L.T("Живая миграция (без остановки)", "Online migration (no downtime)") : L.T("Перезапустить контейнер на новом узле", "Restart the container on the new node"),
            IsChecked = r.IsRunning,
            IsEnabled = r.IsRunning,
        };
        var panel = new StackPanel { Spacing = 12, MinWidth = 360 };
        panel.Children.Add(target);
        panel.Children.Add(online);

        var dialog = new ContentDialog
        {
            Title = L.T($"Мигрировать {GuestTitle(r)}", $"Migrate {GuestTitle(r)}"),
            Content = panel,
            PrimaryButtonText = L.T("Мигрировать", "Migrate"),
            CloseButtonText = L.T("Отмена", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await Dialogs.ShowAsync(dialog, root) != ContentDialogResult.Primary) return;

        try
        {
            var upid = await S.Client.MigrateGuestAsync(node, kind, vmid, (string)target.SelectedItem, online.IsChecked == true);
            S.NotifyTaskStarted(upid);
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(root, L.T("Не удалось начать миграцию", "Cannot start the migration"), ex);
        }
    }

    public static async Task<bool> DeleteGuestAsync(XamlRoot root, ClusterResource r)
    {
        if (r.GuestKind is not { } kind || r.VmId is not { } vmid || r.Node is not { } node) return false;
        if (r.IsRunning)
        {
            await Dialogs.ConfirmAsync(root, L.T("Нельзя удалить", "Cannot remove"), L.T("Сначала остановите гостевую систему.", "Stop the guest first."), "OK");
            return false;
        }

        var confirmBox = new TextBox { Header = L.T($"Для подтверждения введите ID: {vmid}", $"Type the ID to confirm: {vmid}") };
        var purge = new CheckBox { Content = L.T("Удалить также из заданий репликации, резервного копирования и HA", "Also purge from replication, backup and HA jobs"), IsChecked = true };
        var panel = new StackPanel { Spacing = 12, MinWidth = 380 };
        panel.Children.Add(new TextBlock { Text = L.T($"{GuestTitle(r)} и все её диски будут удалены без возможности восстановления.", $"{GuestTitle(r)} and all its disks will be permanently removed."), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(confirmBox);
        panel.Children.Add(purge);

        var dialog = new ContentDialog
        {
            Title = L.T("Удалить?", "Remove?"),
            Content = panel,
            PrimaryButtonText = L.T("Удалить", "Remove"),
            CloseButtonText = L.T("Отмена", "Cancel"),
            DefaultButton = ContentDialogButton.Close,
            IsPrimaryButtonEnabled = false,
        };
        confirmBox.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = confirmBox.Text.Trim() == vmid.ToString();
        if (await Dialogs.ShowAsync(dialog, root) != ContentDialogResult.Primary) return false;

        try
        {
            var upid = await S.Client.DeleteGuestAsync(node, kind, vmid, purge.IsChecked == true);
            S.NotifyTaskStarted(upid);
            return true;
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(root, L.T("Не удалось удалить", "Remove failed"), ex);
            return false;
        }
    }

    #endregion

    #region Nodes

    public static void OpenNodeShell(XamlRoot root, string node)
    {
        if (!EnsureConsoleAvailable(root)) return;
        ConsoleWindow.Show(S.Client, NodeShellUri(node), NodeShellTitle(node));
    }

    public static async Task NodePowerAsync(XamlRoot root, string node, string command)
    {
        var (title, text, button) = command == "reboot"
            ? (L.T("Перезагрузить узел?", "Reboot node?"), L.T($"Узел {node} будет перезагружен. Работающие на нём гостевые системы будут выключены.", $"Node {node} will be rebooted. Guests running on it will be shut down."), L.T("Перезагрузить", "Reboot"))
            : (L.T("Выключить узел?", "Shutdown node?"), L.T($"Узел {node} будет выключен. Включить его снова можно будет только физически или через IPMI.", $"Node {node} will be shut down. You can only power it on again physically or via IPMI."), L.T("Выключить", "Shutdown"));
        if (!await Dialogs.ConfirmAsync(root, title, text, button, destructive: true)) return;
        try
        {
            await S.Client.NodePowerAsync(node, command);
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(root, L.T("Не удалось выполнить команду", "Command failed"), ex);
        }
    }

    public static async Task NodeBulkAsync(XamlRoot root, string node, string action)
    {
        var text = action == "startall"
            ? L.T($"Запустить на узле {node} все VM и контейнеры с включённым автозапуском?", $"Start all VMs and containers with start-at-boot enabled on node {node}?")
            : L.T($"Остановить на узле {node} все VM и контейнеры?", $"Stop all VMs and containers on node {node}?");
        if (!await Dialogs.ConfirmAsync(root, L.T("Подтверждение", "Confirm"), text, action == "startall" ? L.T("Запустить", "Start") : L.T("Остановить", "Stop"), action != "startall")) return;
        try
        {
            S.NotifyTaskStarted(await S.Client.NodeBulkAsync(node, action));
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(root, L.T("Не удалось выполнить действие", "Action failed"), ex);
        }
    }

    #endregion

    private static bool EnsureConsoleAvailable(XamlRoot root)
    {
        if (S.CanUseWebConsole) return true;
        _ = Dialogs.ConfirmAsync(root, L.T("Консоль недоступна", "Console unavailable"),
            L.T("Встроенная консоль Proxmox работает только при входе по паролю: API-токен не даёт доступа к веб-консоли. Выйдите и войдите по паролю.", "The embedded Proxmox console requires a password login: an API token gives no access to the web console. Log out and sign in with a password."), "OK");
        return false;
    }
}
