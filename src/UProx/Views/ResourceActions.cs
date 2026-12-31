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

    /// <summary>Title band at the top of a context menu, as in the web UI ("CT 100"). Not clickable.</summary>
    public static MenuFlyoutItem MenuHeader(string text) => new()
    {
        Text = text,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Style = (Style)Application.Current.Resources["MenuHeaderItemStyle"],
        IsHitTestVisible = false,
        IsTabStop = false,
        Margin = new Thickness(0, 0, 0, 4),
    };

    /// <summary>Context menu of a tree item, laid out like the Proxmox VE web UI menu.</summary>
    public static void BuildMenu(IList<MenuFlyoutItemBase> items, ClusterResource r, XamlRoot root)
    {
        MenuFlyoutItem Item(string text, string glyph, Func<Task> action, bool enabled = true)
        {
            var mi = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled };
            mi.Click += async (_, _) => await action();
            return mi;
        }

        void Header(string text) => items.Add(MenuHeader(text));

        // Migration needs another node; the web UI hides it on a standalone node.
        var clustered = S.Resources.Count(x => x.Type == "node") > 1;

        if (r.IsGuest && r.GuestKind is { } kind && r.VmId is not null && r.Node is not null)
        {
            var qemu = kind == GuestKind.Qemu;
            Header($"{(qemu ? "VM" : "CT")} {r.VmId}");
            if (r.Template)
            {
                if (clustered) items.Add(Item(L.T("Мигрировать…", "Migrate…"), "\uE8AB", () => MigrateAsync(root, r)));
                items.Add(Item(L.T("Клонировать…", "Clone…"), "\uE8C8", () => CloneAsync(root, r)));
                items.Add(new MenuFlyoutSeparator());
                FolderDialogs.AddGuestItems(items, r, root);
                return;
            }

            var running = r.IsRunning;
            var suspended = r.Status is "paused" or "suspended";
            var stopped = !running && !suspended;
            if (qemu)
            {
                // VM menu of the web UI: Start only when it can start, Pause/Hibernate while running, Resume while paused.
                if (stopped) items.Add(Item(L.T("Запустить", "Start"), "\uE768", () => GuestActionAsync(root, r, "start")));
                if (running)
                {
                    items.Add(Item(L.T("Приостановить", "Pause"), "\uE769", () => GuestActionAsync(root, r, "suspend")));
                    items.Add(Item(L.T("Гибернация", "Hibernate"), "\uE896", () => HibernateAsync(root, r)));
                }
                if (suspended) items.Add(Item(L.T("Продолжить", "Resume"), "\uE768", () => GuestActionAsync(root, r, "resume")));
            }
            else items.Add(Item(L.T("Запустить", "Start"), "\uE768", () => GuestActionAsync(root, r, "start"), stopped));
            items.Add(Item(L.T("Выключить", "Shutdown"), "\uE7E8", () => GuestActionAsync(root, r, "shutdown"), !stopped));
            items.Add(Item(L.T("Остановить", "Stop"), "\uE71A", () => GuestActionAsync(root, r, "stop"), !stopped));
            items.Add(Item(L.T("Перезагрузить", "Reboot"), "\uE72C", () => GuestActionAsync(root, r, "reboot"), !stopped));
            items.Add(new MenuFlyoutSeparator());
            if (clustered) items.Add(Item(L.T("Мигрировать…", "Migrate…"), "\uE8AB", () => MigrateAsync(root, r)));
            items.Add(Item(L.T("Клонировать…", "Clone…"), "\uE8C8", () => CloneAsync(root, r)));
            items.Add(Item(L.T("Преобразовать в шаблон", "Convert to template"), "\uE8A5", () => ConvertToTemplateAsync(root, r)));
            items.Add(new MenuFlyoutSeparator());
            FolderDialogs.AddGuestItems(items, r, root);
            items.Add(new MenuFlyoutSeparator());
            items.Add(Item(L.T("Консоль", "Console"), "\uE756", () => { OpenGuestConsole(root, r); return Task.CompletedTask; }));
        }
        else if (r.Type == "node" && r.Node is { } nodeName)
        {
            var online = r.IsOnline;
            Header(L.T($"Узел «{nodeName}»", $"Node '{nodeName}'"));
            items.Add(Item(L.T("Создать VM…", "Create VM…"), "\uE7F4", () => CreateGuestDialog.ShowAsync(root, GuestKind.Qemu, nodeName), online));
            items.Add(Item(L.T("Создать CT…", "Create CT…"), Glyphs.Container, () => CreateGuestDialog.ShowAsync(root, GuestKind.Lxc, nodeName), online));
            items.Add(new MenuFlyoutSeparator());
            items.Add(Item(L.T("Массовый запуск", "Bulk start"), "\uE768", () => NodeBulkAsync(root, nodeName, "startall"), online));
            items.Add(Item(L.T("Массовое выключение", "Bulk shutdown"), "\uE7E8", () => NodeBulkAsync(root, nodeName, "stopall"), online));
            items.Add(new MenuFlyoutSeparator());
            items.Add(Item("Shell", "\uE756", () => { OpenNodeShell(root, nodeName); return Task.CompletedTask; }, online));
            items.Add(new MenuFlyoutSeparator());
            items.Add(Item(L.T("Перезагрузить узел", "Reboot node"), "\uE72C", () => NodePowerAsync(root, nodeName, "reboot"), online));
            items.Add(Item(L.T("Выключить узел", "Shutdown node"), "\uE7E8", () => NodePowerAsync(root, nodeName, "shutdown"), online));
        }
    }

    public static async Task HibernateAsync(XamlRoot root, ClusterResource r)
    {
        if (r.VmId is not { } vmid || r.Node is not { } node) return;
        if (!await Dialogs.ConfirmAsync(root, L.T("Гибернация", "Hibernate"),
                L.T($"Сохранить память {GuestTitle(r)} на диск и выключить её? Запуск вернёт её в то же состояние.", $"Save the memory of {GuestTitle(r)} to disk and power it off? Starting it resumes the same state."),
                L.T("Гибернация", "Hibernate")))
            return;
        try
        {
            S.NotifyTaskStarted(await S.Client.HibernateAsync(node, vmid));
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(root, L.T("Не удалось выполнить действие", "Action failed"), ex);
        }
    }

    public static async Task ConvertToTemplateAsync(XamlRoot root, ClusterResource r)
    {
        if (r.GuestKind is not { } kind || r.VmId is not { } vmid || r.Node is not { } node) return;
        if (!r.IsStopped)
        {
            await Dialogs.ConfirmAsync(root, L.T("Преобразовать в шаблон", "Convert to template"),
                L.T($"Сначала выключите {GuestTitle(r)}: в шаблон превращается только остановленная машина.", $"Shut down {GuestTitle(r)} first: only a stopped guest can become a template."), "OK");
            return;
        }
        if (!await Dialogs.ConfirmAsync(root, L.T("Преобразовать в шаблон?", "Convert to template?"),
                L.T($"{GuestTitle(r)} станет шаблоном. Запускать шаблон нельзя, только клонировать; обратно в обычную машину его не превратить.",
                    $"{GuestTitle(r)} becomes a template. A template cannot be started, only cloned, and cannot be turned back into a regular guest."),
                L.T("Преобразовать", "Convert"), destructive: true))
            return;
        try
        {
            S.NotifyTaskStarted(await S.Client.ConvertToTemplateAsync(node, kind, vmid));
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(root, L.T("Не удалось преобразовать в шаблон", "Convert to template failed"), ex);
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
        if (r.GuestKind is null || r.VmId is null || r.Node is null) return;
        ConsoleWindow.Show(S, GuestConsoleTarget(r));
    }

    public static ConsoleTarget GuestConsoleTarget(ClusterResource r)
        => new(r.Node!, r.GuestKind, r.VmId, r.Name, $"{GuestTitle(r)} — {L.T("консоль", "console")}");

    public static ConsoleTarget NodeShellTarget(string node)
        => new(node, null, null, null, L.T($"Узел {node} — Shell", $"Node {node} — Shell"));

    /// <summary>Node shell running the package upgrade (apt dist-upgrade), as the web UI's Updates → Upgrade.</summary>
    public static ConsoleTarget NodeUpgradeTarget(string node)
        => new(node, null, null, null, L.T($"Узел {node} — установка обновлений", $"Node {node} — upgrade"), "upgrade");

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

        var idBox = new NumberBox { Header = L.T("Новый ID", "New ID"), Value = nextId, Minimum = 100, Maximum = 999999999, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden };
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
            GuestFolders.ForgetWhenGone(vmid);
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
        ConsoleWindow.Show(S, NodeShellTarget(node));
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
}
