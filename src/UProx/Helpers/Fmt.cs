using System.Globalization;

namespace UProx.Helpers;

/// <summary>Human-readable formatting used across the UI.</summary>
public static class Fmt
{
    private static readonly string[] UnitsRu = { "Б", "КиБ", "МиБ", "ГиБ", "ТиБ", "ПиБ" };
    private static readonly string[] UnitsEn = { "B", "KiB", "MiB", "GiB", "TiB", "PiB" };

    private static string[] Units => L.IsRussian ? UnitsRu : UnitsEn;

    public const string Dash = "—";

    public static string Bytes(double? bytes)
    {
        if (bytes is null || double.IsNaN(bytes.Value)) return Dash;
        var v = bytes.Value;
        var i = 0;
        while (Math.Abs(v) >= 1024 && i < Units.Length - 1)
        {
            v /= 1024;
            i++;
        }
        return i == 0 ? $"{v:0} {Units[i]}" : $"{v:0.##} {Units[i]}";
    }

    public static string Rate(double? bytesPerSecond) => bytesPerSecond is null ? Dash : Bytes(bytesPerSecond) + L.T("/с", "/s");

    public static string UsedOf(double? used, double? total)
    {
        if (total is null or <= 0) return Bytes(used);
        return L.T($"{Bytes(used)} из {Bytes(total)} ({Percent(used / total)})", $"{Bytes(used)} of {Bytes(total)} ({Percent(used / total)})");
    }

    /// <param name="fraction">0..1</param>
    public static string Percent(double? fraction)
        => fraction is null || double.IsNaN(fraction.Value) ? Dash : (fraction.Value * 100).ToString("0.#", CultureInfo.CurrentCulture) + " %";

    public static double Ratio(double? used, double? total)
        => total is > 0 && used is not null ? Math.Clamp(used.Value / total.Value, 0, 1) : 0;

    public static string Uptime(long? seconds)
    {
        if (seconds is null or <= 0) return Dash;
        var t = TimeSpan.FromSeconds(seconds.Value);
        return t.Days > 0 ? L.T($"{t.Days} д {t:hh\\:mm\\:ss}", $"{t.Days} day{(t.Days == 1 ? "" : "s")} {t:hh\\:mm\\:ss}") : t.ToString("hh\\:mm\\:ss");
    }

    public static string UnixTime(long? seconds)
        => seconds is null or <= 0 ? Dash : DateTimeOffset.FromUnixTimeSeconds(seconds.Value).ToLocalTime().ToString(L.T("dd.MM.yyyy HH:mm:ss", "yyyy-MM-dd HH:mm:ss"));

    public static string UnixTimeShort(long? seconds)
    {
        if (seconds is null or <= 0) return Dash;
        var dt = DateTimeOffset.FromUnixTimeSeconds(seconds.Value).ToLocalTime();
        return dt.Date == DateTime.Today ? dt.ToString("HH:mm:ss") : dt.ToString(L.T("dd.MM HH:mm", "MM-dd HH:mm"));
    }

    public static string GuestStatus(string? status, string? qmpStatus = null) => (qmpStatus ?? status) switch
    {
        "running" => L.T("Работает", "Running"),
        "stopped" => L.T("Остановлена", "Stopped"),
        "paused" => L.T("Приостановлена", "Paused"),
        "suspended" => L.T("Гибернация", "Hibernated"),
        "prelaunch" => L.T("Подготовка", "Prelaunch"),
        "online" => L.T("В сети", "Online"),
        "offline" => L.T("Не в сети", "Offline"),
        "available" => L.T("Доступно", "Available"),
        "unknown" => L.T("Неизвестно", "Unknown"),
        null or "" => Dash,
        var s => s,
    };

    private static readonly Dictionary<string, (string Prefix, string Ru, string En)> TaskTypes = new()
    {
        ["qmstart"] = ("VM", "Запуск", "Start"),
        ["qmstop"] = ("VM", "Остановка", "Stop"),
        ["qmshutdown"] = ("VM", "Выключение", "Shutdown"),
        ["qmreboot"] = ("VM", "Перезагрузка", "Reboot"),
        ["qmreset"] = ("VM", "Сброс", "Reset"),
        ["qmsuspend"] = ("VM", "Гибернация", "Hibernate"),
        ["qmpause"] = ("VM", "Пауза", "Pause"),
        ["qmresume"] = ("VM", "Возобновление", "Resume"),
        ["qmcreate"] = ("VM", "Создание", "Create"),
        ["qmdestroy"] = ("VM", "Удаление", "Destroy"),
        ["qmclone"] = ("VM", "Клонирование", "Clone"),
        ["qmigrate"] = ("VM", "Миграция", "Migrate"),
        ["qmsnapshot"] = ("VM", "Создание снапшота", "Take snapshot"),
        ["qmrollback"] = ("VM", "Откат к снапшоту", "Rollback"),
        ["qmdelsnapshot"] = ("VM", "Удаление снапшота", "Delete snapshot"),
        ["qmconfig"] = ("VM", "Изменение конфигурации", "Update configuration"),
        ["qmmove"] = ("VM", "Перемещение диска", "Move disk"),
        ["qmrestore"] = ("VM", "Восстановление", "Restore"),
        ["qmtemplate"] = ("VM", "Преобразование в шаблон", "Convert to template"),
        ["qmigrate_remote"] = ("VM", "Удалённая миграция", "Remote migrate"),
        ["vncproxy"] = ("VM/CT", "Консоль", "Console"),
        ["vncshell"] = ("", "Shell", "Shell"),
        ["spiceproxy"] = ("VM/CT", "Консоль SPICE", "SPICE console"),
        ["spiceshell"] = ("", "Shell (SPICE)", "Shell (SPICE)"),
        ["termproxy"] = ("VM/CT", "Консоль (xterm.js)", "Console (xterm.js)"),
        ["vzstart"] = ("CT", "Запуск", "Start"),
        ["vzstop"] = ("CT", "Остановка", "Stop"),
        ["vzshutdown"] = ("CT", "Выключение", "Shutdown"),
        ["vzreboot"] = ("CT", "Перезагрузка", "Reboot"),
        ["vzsuspend"] = ("CT", "Приостановка", "Suspend"),
        ["vzresume"] = ("CT", "Возобновление", "Resume"),
        ["vzcreate"] = ("CT", "Создание", "Create"),
        ["vzdestroy"] = ("CT", "Удаление", "Destroy"),
        ["vzclone"] = ("CT", "Клонирование", "Clone"),
        ["vzmigrate"] = ("CT", "Миграция", "Migrate"),
        ["vzsnapshot"] = ("CT", "Создание снапшота", "Take snapshot"),
        ["vzrollback"] = ("CT", "Откат к снапшоту", "Rollback"),
        ["vzdelsnapshot"] = ("CT", "Удаление снапшота", "Delete snapshot"),
        ["vztemplate"] = ("CT", "Преобразование в шаблон", "Convert to template"),
        ["vzmount"] = ("CT", "Монтирование", "Mount"),
        ["vzumount"] = ("CT", "Размонтирование", "Unmount"),
        ["vzdump"] = ("VM/CT", "Резервное копирование", "Backup"),
        ["move_volume"] = ("CT", "Перемещение тома", "Move volume"),
        ["resize"] = ("", "Изменение размера диска", "Resize disk"),
        ["startall"] = ("", "Массовый запуск VM и контейнеров", "Bulk start VMs and containers"),
        ["stopall"] = ("", "Массовая остановка VM и контейнеров", "Bulk stop VMs and containers"),
        ["suspendall"] = ("", "Массовая гибернация", "Bulk hibernate"),
        ["migrateall"] = ("", "Массовая миграция", "Bulk migrate"),
        ["srvstart"] = ("Служба|Service", "Запуск", "Start"),
        ["srvstop"] = ("Служба|Service", "Остановка", "Stop"),
        ["srvrestart"] = ("Служба|Service", "Перезапуск", "Restart"),
        ["srvreload"] = ("Служба|Service", "Перезагрузка конфигурации", "Reload"),
        ["aptupdate"] = ("", "Обновление списка пакетов", "Update package database"),
        ["imgcopy"] = ("", "Копирование образа", "Copy image"),
        ["imgdel"] = ("", "Удаление образа", "Delete image"),
        ["download"] = ("", "Загрузка", "Download"),
        ["hamigrate"] = ("HA", "Миграция", "Migrate"),
        ["hastart"] = ("HA", "Запуск", "Start"),
        ["hastop"] = ("HA", "Остановка", "Stop"),
        ["hashutdown"] = ("HA", "Выключение", "Shutdown"),
        ["acmenewcert"] = ("", "Заказ сертификата ACME", "Order ACME certificate"),
        ["acmerenew"] = ("", "Обновление сертификата ACME", "Renew ACME certificate"),
        ["reboot"] = ("", "Перезагрузка узла", "Reboot node"),
        ["shutdown"] = ("", "Выключение узла", "Shutdown node"),
        ["pull_file"] = ("", "Загрузка файла", "Download file"),
        ["zfscreate"] = ("ZFS", "Создание пула", "Create pool"),
        ["dircreate"] = ("Каталог|Directory", "Создание хранилища", "Create storage"),
        ["lvmcreate"] = ("LVM", "Создание группы томов", "Create volume group"),
        ["lvmthincreate"] = ("LVM-Thin", "Создание пула", "Create pool"),
        ["diskinit"] = ("Диск|Disk", "Инициализация GPT", "Initialize GPT"),
        ["wipedisk"] = ("Диск|Disk", "Очистка", "Wipe"),
    };

    public static string TaskDescription(string? type, string? id)
    {
        if (type != null && TaskTypes.TryGetValue(type, out var d))
        {
            var text = L.T(d.Ru, d.En);
            var prefix = d.Prefix.Contains('|') ? L.T(d.Prefix.Split('|')[0], d.Prefix.Split('|')[1]) : d.Prefix;
            if (string.IsNullOrEmpty(id)) return text;
            return string.IsNullOrEmpty(prefix) ? $"{text} {id}" : $"{prefix} {id} — {text}";
        }
        return string.IsNullOrEmpty(id) ? type ?? "?" : $"{type} {id}";
    }

    public static string TaskStatus(string? status, bool running)
    {
        if (running) return L.T("Выполняется…", "Running…");
        return status switch
        {
            "OK" => "OK",
            null or "" => L.T("Неизвестно", "Unknown"),
            var s when s.StartsWith("WARNINGS", StringComparison.Ordinal) => L.T("Предупреждения", "Warnings") + s["WARNINGS".Length..],
            var s => L.T("Ошибка: ", "Error: ") + s,
        };
    }
}
