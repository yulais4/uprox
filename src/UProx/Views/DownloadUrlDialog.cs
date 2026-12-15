using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UProx.Helpers;
using UProx.Services;

namespace UProx.Views;

/// <summary>"Download from URL": the node fetches the file into the storage itself (POST .../download-url).</summary>
public static class DownloadUrlDialog
{
    /// <summary>The started download: task UPID, file name and the size the URL reported.</summary>
    public sealed record Started(string? Upid, string FileName, long? Size);

    public static async Task<Started?> ShowAsync(XamlRoot root, Session s, string node, string storage, List<Opt> contents)
    {
        long? reportedSize = null;
        var url = new TextBox { Header = "URL", PlaceholderText = "https://…" };
        var query = new Button { Content = L.T("Проверить ссылку", "Query URL"), VerticalAlignment = VerticalAlignment.Bottom };
        var urlRow = new Grid { ColumnSpacing = 8 };
        urlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        urlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        urlRow.Children.Add(url);
        Grid.SetColumn(query, 1);
        urlRow.Children.Add(query);

        var info = new TextBlock { Style = (Style)Application.Current.Resources["LabelTextStyle"], TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        var content = FormLayout.Combo(L.T("Тип содержимого", "Content type"), contents, contents[0].Value);
        var fileName = new TextBox { Header = L.T("Имя файла", "File name") };
        var compression = FormLayout.Combo(L.T("Распаковать после скачивания", "Decompress after download"), new[]
        {
            new Opt("", L.T("Нет", "No")), new Opt("gz", "gzip (.gz)"), new Opt("lzo", "lzo (.lzo)"), new Opt("zst", "zstd (.zst)"), new Opt("bz2", "bzip2 (.bz2)"),
        }, "");
        var algorithm = FormLayout.Combo(L.T("Контрольная сумма", "Checksum"), new[]
        {
            new Opt("", L.T("Не проверять", "Do not verify")), new Opt("md5", "MD5"), new Opt("sha1", "SHA-1"), new Opt("sha224", "SHA-224"),
            new Opt("sha256", "SHA-256"), new Opt("sha384", "SHA-384"), new Opt("sha512", "SHA-512"),
        }, "");
        var checksum = new TextBox { Header = L.T("Значение суммы", "Checksum value"), IsEnabled = false, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas") };
        var verify = new CheckBox { Content = L.T("Проверять сертификат TLS сайта", "Verify the site's TLS certificate"), IsChecked = true };
        var error = new InfoBar { IsOpen = false, IsClosable = false, Severity = InfoBarSeverity.Error };

        void UpdateState()
        {
            compression.Visibility = FormLayout.Value(content) == "iso" ? Visibility.Visible : Visibility.Collapsed;
            checksum.IsEnabled = FormLayout.Value(algorithm).Length > 0;
        }
        content.SelectionChanged += (_, _) => UpdateState();
        algorithm.SelectionChanged += (_, _) => UpdateState();
        url.TextChanged += (_, _) =>
        {
            // Suggest the last path segment until the user edits the name.
            if (Uri.TryCreate(url.Text.Trim(), UriKind.Absolute, out var u) && u.Segments.Length > 0)
                fileName.PlaceholderText = Uri.UnescapeDataString(u.Segments[^1].Trim('/'));
        };
        query.Click += async (_, _) =>
        {
            error.IsOpen = false;
            if (!Uri.TryCreate(url.Text.Trim(), UriKind.Absolute, out _)) return;
            query.IsEnabled = false;
            try
            {
                var meta = await s.Client.QueryUrlMetadataAsync(node, url.Text.Trim(), verify.IsChecked == true);
                if (!string.IsNullOrEmpty(meta.Filename)) fileName.Text = meta.Filename;
                var parts = new List<string>();
                reportedSize = meta.Size is > 0 ? meta.Size : null;
                if (meta.Size is > 0) parts.Add(L.T("Размер: ", "Size: ") + Fmt.Bytes(meta.Size));
                if (!string.IsNullOrEmpty(meta.Mimetype)) parts.Add(L.T("Тип: ", "Type: ") + meta.Mimetype);
                info.Text = parts.Count > 0 ? string.Join(" · ", parts) : L.T("Сервер не сообщил размер файла.", "The server did not report the file size.");
                info.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                error.Message = Dialogs.Describe(ex);
                error.IsOpen = true;
            }
            finally
            {
                query.IsEnabled = true;
            }
        };

        var panel = new StackPanel { Spacing = 12, Width = 480 };
        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = L.T($"Узел {node} сам скачает файл в хранилище {storage}; через этот компьютер он не пройдёт.",
                $"Node {node} downloads the file into storage {storage} itself; it does not pass through this computer."),
        });
        panel.Children.Add(error);
        panel.Children.Add(urlRow);
        panel.Children.Add(info);
        panel.Children.Add(content);
        panel.Children.Add(fileName);
        panel.Children.Add(compression);
        panel.Children.Add(algorithm);
        panel.Children.Add(checksum);
        panel.Children.Add(verify);
        UpdateState();

        var dialog = FormLayout.Dialog(L.T("Скачать по ссылке", "Download from URL"), panel, L.T("Скачать", "Download"));
        Started? started = null;
        dialog.PrimaryButtonClick += async (d, e) =>
        {
            var deferral = e.GetDeferral();
            try
            {
                error.IsOpen = false;
                var u = url.Text.Trim();
                var name = fileName.Text.Trim().Length > 0 ? fileName.Text.Trim() : fileName.PlaceholderText;
                if (!Uri.TryCreate(u, UriKind.Absolute, out var parsed) || parsed.Scheme is not ("http" or "https" or "ftp"))
                    throw new ArgumentException(L.T("Укажите ссылку http://, https:// или ftp://.", "Enter an http://, https:// or ftp:// link."));
                if (string.IsNullOrEmpty(name)) throw new ArgumentException(L.T("Укажите имя файла.", "Enter a file name."));
                var algo = FormLayout.Value(algorithm);
                if (algo.Length > 0 && checksum.Text.Trim().Length == 0)
                    throw new ArgumentException(L.T("Укажите значение контрольной суммы.", "Enter the checksum value."));
                var kind = FormLayout.Value(content);
                var upid = await s.Client.DownloadUrlToStorageAsync(node, storage, kind, u, name, verify.IsChecked == true,
                    algo, checksum.Text, kind == "iso" ? FormLayout.Value(compression) : null);
                s.NotifyTaskStarted(upid);
                started = new Started(upid, name, reportedSize);
            }
            catch (Exception ex)
            {
                error.Message = Dialogs.Describe(ex);
                error.IsOpen = true;
                e.Cancel = true;
            }
            finally
            {
                deferral.Complete();
            }
        };
        await Dialogs.ShowAsync(dialog, root);
        return started;
    }
}
