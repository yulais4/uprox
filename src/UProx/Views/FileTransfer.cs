using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UProx.Controls;
using UProx.Core;
using UProx.Core.Models;
using UProx.Helpers;
using UProx.Services;
using Windows.Storage.Pickers;

namespace UProx.Views;

/// <summary>
/// File transfers the Proxmox API cannot do: downloading volumes (backups, ISO images, templates, disk images)
/// to this computer and uploading backups. They go straight to the node over SFTP (SSH).
/// </summary>
public static partial class FileTransfer
{
    /// <summary>File names vzdump produces; Proxmox lists only backups named like this.</summary>
    [GeneratedRegex(@"^vzdump-(lxc|openvz|qemu)-\d+-\d{4}_\d{2}_\d{2}-\d{2}_\d{2}_\d{2}\.(tgz|(tar|vma)(\.(gz|lzo|zst|bz2))?)$")]
    public static partial Regex BackupName();

    private static string SecretKey(Session s) => s.Profile.Id + "/ssh";

    private static string HostKeyId(string host, int port) => port == 22 ? host : $"{host}:{port}";

    /// <summary>The address the user connected to for the local node, the cluster address for other nodes.</summary>
    private static async Task<string> NodeHostAsync(Session s, string node)
    {
        try
        {
            var status = await s.Client.GetClusterStatusAsync();
            var item = status.FirstOrDefault(i => i.Type == "node" && i.Name == node);
            if (item is { Local: false, Ip.Length: > 0 }) return item.Ip!;
        }
        catch (Exception ex)
        {
            Log.Info("cluster/status for SSH: " + ex.Message);
        }
        return s.Profile.Host;
    }

    /// <summary>Opens SFTP to the node, asking for the password and confirming the host key when needed. Null when the user cancelled.</summary>
    public static async Task<NodeFiles?> ConnectAsync(XamlRoot root, Session s, string node, TransferBar? bar, CancellationToken ct)
    {
        var host = await NodeHostAsync(s, node);
        var port = s.Profile.SshPort is > 0 and < 65536 ? s.Profile.SshPort : 22;
        var user = s.Profile.SshUser
            ?? (s.Profile.AuthMode == AuthMode.Ticket && s.Profile.Realm == "pam" ? s.Profile.Username : "root");
        var password = s.SshPassword ?? SecretStore.Get(SecretKey(s));
        string? error = null;
        var remember = false;
        var asked = false;
        while (true)
        {
            if (password is null)
            {
                var c = await AskCredentialsAsync(root, node, host, user, port, error);
                if (c is null) return null;
                (user, password, port, remember) = c.Value;
                asked = true;
            }
            bar?.SetStatus(L.T($"подключение к {host} по SSH…", $"connecting to {host} over SSH…"));
            var keyId = HostKeyId(host, port);
            s.Profile.SshHostKeys.TryGetValue(keyId, out var known);
            try
            {
                var files = await NodeFiles.ConnectAsync(host, port, user, password, known, ct);
                if (asked)
                {
                    s.SshPassword = password;
                    s.Profile.SshUser = user;
                    s.Profile.SshPort = port;
                    if (remember) SecretStore.Save(SecretKey(s), password);
                    else SecretStore.Remove(SecretKey(s));
                    SettingsService.Save();
                }
                return files;
            }
            catch (SshHostKeyException hk) when (hk.Expected is null)
            {
                if (!await ConfirmHostKeyAsync(root, host, hk)) return null;
                s.Profile.SshHostKeys[keyId] = hk.Fingerprint;
                SettingsService.Save();
            }
            catch (UnauthorizedAccessException ex)
            {
                error = ex.Message;
                password = null;
                s.SshPassword = null;
            }
            catch (Exception ex) when (ex is System.Net.Sockets.SocketException or Renci.SshNet.Common.SshOperationTimeoutException)
            {
                throw new IOException(L.T(
                    $"Не удалось подключиться к {host}:{port} по SSH ({ex.Message}). Проверьте, что SSH на узле доступен с этого компьютера.",
                    $"Cannot connect to {host}:{port} over SSH ({ex.Message}). Check that SSH on the node is reachable from this computer."), ex);
            }
        }
    }

    private static async Task<(string User, string Password, int Port, bool Remember)?> AskCredentialsAsync(
        XamlRoot root, string node, string host, string user, int port, string? error)
    {
        var panel = new StackPanel { Spacing = 12, Width = 420 };
        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = L.T(
                $"API Proxmox не умеет отдавать файлы и принимать резервные копии, поэтому они передаются напрямую с узла {node} ({host}) по SFTP. Нужна учётная запись SSH на узле.",
                $"The Proxmox API cannot send files or accept backups, so they are transferred directly from node {node} ({host}) over SFTP. An SSH account on the node is needed."),
        });
        if (error != null) panel.Children.Add(new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Error, Message = error });
        var userBox = new TextBox { Header = L.T("Пользователь SSH", "SSH user"), Text = user };
        var passBox = new PasswordBox { Header = L.T("Пароль", "Password") };
        var portBox = new NumberBox { Header = L.T("Порт SSH", "SSH port"), Value = port, Minimum = 1, Maximum = 65535, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, Width = 140, HorizontalAlignment = HorizontalAlignment.Left };
        var rememberBox = new CheckBox { Content = L.T("Запомнить пароль (в диспетчере учётных данных Windows)", "Remember password (in Windows Credential Manager)") };
        panel.Children.Add(userBox);
        panel.Children.Add(passBox);
        panel.Children.Add(portBox);
        panel.Children.Add(rememberBox);
        var dialog = new ContentDialog
        {
            Title = L.T("Подключение по SSH", "SSH connection"),
            Content = panel,
            PrimaryButtonText = L.T("Подключиться", "Connect"),
            CloseButtonText = L.T("Отмена", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.PrimaryButtonClick += (_, e) =>
        {
            if (userBox.Text.Trim().Length == 0 || passBox.Password.Length == 0) e.Cancel = true;
        };
        dialog.Opened += (_, _) => passBox.Focus(FocusState.Programmatic);
        if (await Dialogs.ShowAsync(dialog, root) != ContentDialogResult.Primary) return null;
        var p = double.IsNaN(portBox.Value) ? 22 : (int)portBox.Value;
        return (userBox.Text.Trim(), passBox.Password, p, rememberBox.IsChecked == true);
    }

    private static async Task<bool> ConfirmHostKeyAsync(XamlRoot root, string host, SshHostKeyException hk)
    {
        var file = hk.KeyType switch
        {
            "ssh-ed25519" => "ssh_host_ed25519_key.pub",
            var t when t.StartsWith("ecdsa", StringComparison.Ordinal) => "ssh_host_ecdsa_key.pub",
            _ => "ssh_host_rsa_key.pub",
        };
        var panel = new StackPanel { Spacing = 10, Width = 460 };
        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = L.T($"Первое подключение к {host} по SSH. Ключ узла ({hk.KeyType}):", $"First SSH connection to {host}. Node key ({hk.KeyType}):"),
        });
        panel.Children.Add(new TextBox { Text = hk.Fingerprint, IsReadOnly = true, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas") });
        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["LabelTextStyle"],
            Text = L.T($"Сверьте его с выводом команды на узле: ssh-keygen -lf /etc/ssh/{file}. Ключ будет запомнен; при его смене подключение будет запрещено.",
                $"Compare it with the output of this command on the node: ssh-keygen -lf /etc/ssh/{file}. The key will be remembered; if it changes, the connection will be refused."),
        });
        var dialog = new ContentDialog
        {
            Title = L.T("Подтвердите ключ узла", "Confirm node key"),
            Content = panel,
            PrimaryButtonText = L.T("Доверять", "Trust"),
            CloseButtonText = L.T("Отмена", "Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        return await Dialogs.ShowAsync(dialog, root) == ContentDialogResult.Primary;
    }

    /// <summary>Saves a volume (backup, ISO, template, disk image file) to this computer.</summary>
    public static async Task DownloadVolumeAsync(XamlRoot root, Session s, string node, string storage, string volId, TransferBar bar)
    {
        if (bar.IsBusy) return;
        VolumeInfo info;
        try
        {
            info = await s.Client.GetVolumeInfoAsync(node, storage, volId);
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(root, L.T("Не удалось получить сведения о файле", "Cannot get file details"), ex);
            return;
        }
        var path = info.Path ?? "";
        if (!path.StartsWith('/') || path.StartsWith("/dev/", StringComparison.Ordinal))
        {
            await Dialogs.ConfirmAsync(root, L.T("Нельзя скачать", "Cannot download"),
                L.T($"«{volId}» хранится не файлом, а блочным устройством или во внешнем хранилище (LVM, ZFS, Ceph RBD, PBS). Сделайте резервную копию на файловое хранилище и скачайте её.",
                    $"\"{volId}\" is not stored as a file but as a block device or in external storage (LVM, ZFS, Ceph RBD, PBS). Back it up to a file-based storage and download the backup."),
                "OK");
            return;
        }
        var name = path[(path.LastIndexOf('/') + 1)..];
        var ext = System.IO.Path.GetExtension(name);
        var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.Downloads, SuggestedFileName = name };
        picker.FileTypeChoices.Add(L.T("Файл", "File"), new List<string> { ext.Length > 1 ? ext : ".bin" });
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
        var target = await picker.PickSaveFileAsync();
        if (target is null) return;

        var title = L.T($"Скачивание {name}", $"Downloading {name}");
        var completed = false;
        var ok = await bar.RunAsync(title, async (progress, ct) =>
        {
            using var files = await ConnectAsync(root, s, node, bar, ct);
            if (files is null) return;
            var size = await files.SizeAsync(path, ct) ?? throw new IOException(L.T($"{path} — не обычный файл.", $"{path} is not a regular file."));
            bar.Total = size;
            try
            {
                await using (var fs = new FileStream(target.Path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true))
                    await files.DownloadAsync(path, fs, progress, ct);
                completed = true;
            }
            catch
            {
                TryDelete(target.Path);
                throw;
            }
        });
        if (ok && completed) Log.Info($"Downloaded {volId} to {target.Path}");
    }

    /// <summary>Uploads a vzdump backup file into the storage's dump directory.</summary>
    public static async Task<bool> UploadBackupAsync(XamlRoot root, Session s, string node, string storage, string localPath, TransferBar bar)
    {
        var name = System.IO.Path.GetFileName(localPath);
        if (!BackupName().IsMatch(name))
        {
            await Dialogs.ConfirmAsync(root, L.T("Неподходящее имя файла", "Unsuitable file name"),
                L.T($"Proxmox показывает только резервные копии с именем вида vzdump-qemu-100-2025_01_31-12_00_00.vma.zst (или vzdump-lxc-…tar.zst). Переименуйте «{name}», сохранив тип, номер и дату.",
                    $"Proxmox only lists backups named like vzdump-qemu-100-2025_01_31-12_00_00.vma.zst (or vzdump-lxc-…tar.zst). Rename \"{name}\", keeping the type, ID and date."),
                "OK");
            return false;
        }
        StorageConfig cfg;
        try
        {
            cfg = await s.Client.GetStorageConfigAsync(storage);
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(root, L.T("Не удалось прочитать настройки хранилища", "Cannot read storage settings"), ex);
            return false;
        }
        if (string.IsNullOrEmpty(cfg.Path))
        {
            await Dialogs.ConfirmAsync(root, L.T("Нельзя загрузить", "Cannot upload"),
                L.T($"Резервную копию можно загрузить только на файловое хранилище (каталог, NFS, CIFS, CephFS). Хранилище {storage} имеет тип {cfg.Type}.",
                    $"A backup can only be uploaded to a file-based storage (directory, NFS, CIFS, CephFS). Storage {storage} is of type {cfg.Type}."),
                "OK");
            return false;
        }
        var remote = cfg.Path.TrimEnd('/') + "/dump/" + name;
        return await bar.RunAsync(L.T($"Загрузка {name}", $"Uploading {name}"), async (progress, ct) =>
        {
            using var files = await ConnectAsync(root, s, node, bar, ct) ?? throw new OperationCanceledException();
            await using var fs = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
            bar.Total = fs.Length;
            await files.UploadAsync(fs, remote, progress, ct);
        });
    }

    // wget output in the download-url task log: "Length: 663748608 (633M) [...]" and
    // "  32768K ........ ........ ........ ........  5% 30.1M 19s".
    [GeneratedRegex(@"^Length:\s*(\d+)")]
    private static partial Regex WgetLength();

    [GeneratedRegex(@"\s(\d{1,3})%\s")]
    private static partial Regex WgetPercent();

    /// <summary>
    /// Follows a download-url task on the node: progress from the wget lines of its log.
    /// Cancelling stops the task on the node.
    /// </summary>
    public static async Task TrackDownloadTaskAsync(Session s, string upid, long? size, TransferBar bar, IProgress<long> progress, CancellationToken ct)
    {
        long? length = size;
        if (length is > 0) bar.Total = length;
        var seen = 0;
        double percent = 0;
        bar.SetStatus(L.T("Узел подключается к сайту…", "The node is connecting to the site…"));
        try
        {
            while (true)
            {
                var lines = await s.Client.GetTaskLogAsync(upid, seen, 1000, ct);
                foreach (var line in lines)
                {
                    seen = Math.Max(seen, line.N);
                    var t = (line.T ?? "").TrimStart();
                    if (WgetLength().Match(t) is { Success: true } m && long.TryParse(m.Groups[1].Value, out var len) && len > 0)
                    {
                        length = len;
                        bar.Total = len;
                    }
                    else if (WgetPercent().Match(t + " ") is { Success: true } p && double.TryParse(p.Groups[1].Value, out var pct))
                        percent = Math.Max(percent, pct);
                }
                if (percent > 0)
                {
                    if (length is > 0) progress.Report((long)(length.Value * percent / 100));
                    else bar.SetStatus($"{percent:0} %");
                }

                var status = await s.Client.GetTaskStatusAsync(upid, ct);
                if (status.Status == "stopped")
                {
                    if (status.ExitStatus != "OK")
                        throw new IOException(L.T($"Задача скачивания завершилась с ошибкой: {status.ExitStatus}", $"The download task failed: {status.ExitStatus}"));
                    if (length is > 0) progress.Report(length.Value);
                    return;
                }
                await Task.Delay(1000, ct);
            }
        }
        catch (OperationCanceledException)
        {
            try
            {
                await s.Client.StopTaskAsync(upid, CancellationToken.None);
            }
            catch (Exception ex)
            {
                Log.Info("Stop download task: " + ex.Message);
            }
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex)
        {
            Log.Info($"Cannot remove partial file {path}: {ex.Message}");
        }
    }
}
