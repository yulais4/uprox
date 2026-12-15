using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using UProx.Core;
using UProx.Core.Models;
using UProx.Helpers;
using UProx.Services;

namespace UProx.Pages;

/// <summary>What the login page shows: a saved profile (optionally connecting at once) or an empty form.</summary>
public sealed record LoginRequest(string? ProfileId, bool New = false, bool AutoConnect = false, string? Message = null);

public sealed partial class LoginPage : Page
{
    private static readonly AccessDomain[] DefaultRealms =
    {
        new() { Realm = "pam", Comment = "Linux PAM" },
        new() { Realm = "pve", Comment = "Proxmox VE" },
    };

    private ServerProfile? _selected;
    private bool _busy;

    /// <summary>Saved profile shown in the form (null for a new connection).</summary>
    public string? ProfileId => _selected?.Id;

    public LoginPage()
    {
        InitializeComponent();
        AuthModeRadios.Items.Add(L.T("Пароль", "Password"));
        AuthModeRadios.Items.Add(L.T("API-токен", "API token"));
        AuthModeRadios.SelectedIndex = 0;
        SetRealms(DefaultRealms, "pam");
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        App.MainWindow.SetSubtitle(null);
        var request = e.Parameter as LoginRequest ?? new LoginRequest(SettingsService.Current.LastServerId, Message: e.Parameter as string);
        var servers = SettingsService.Current.Servers;
        var profile = request.New
            ? null
            : servers.FirstOrDefault(s => s.Id == request.ProfileId) ?? servers.OrderByDescending(s => s.LastUsed ?? DateTime.MinValue).FirstOrDefault();
        FillForm(profile);
        if (!string.IsNullOrEmpty(request.Message))
            ShowError(request.Message, InfoBarSeverity.Warning);

        // Switching from the menu: connect at once when the secret is remembered.
        if (request.AutoConnect && profile is { RememberSecret: true } && SecretStore.Get(profile.Id) is { Length: > 0 })
            DispatcherQueue.TryEnqueue(() => Connect_Click(this, new RoutedEventArgs()));
        else if (profile is null)
            DispatcherQueue.TryEnqueue(() => HostBox.Focus(FocusState.Programmatic));
    }

    private void FillForm(ServerProfile? p)
    {
        _selected = p;
        DeleteServerButton.Visibility = p != null ? Visibility.Visible : Visibility.Collapsed;
        HostBox.Text = p?.Host ?? "";
        PortBox.Value = p?.Port ?? 8006;
        NameBox.Text = p?.Name ?? "";
        AuthModeRadios.SelectedIndex = p?.AuthMode == AuthMode.ApiToken ? 1 : 0;
        UserBox.Text = p?.Username ?? "root";
        SetRealms(DefaultRealms, p?.Realm ?? "pam");
        TokenIdBox.Text = p?.TokenId ?? "";
        RememberBox.IsChecked = p?.RememberSecret ?? false;

        var secret = p is { RememberSecret: true } ? SecretStore.Get(p.Id) : null;
        PasswordBox.Password = p?.AuthMode == AuthMode.ApiToken ? "" : secret ?? "";
        TokenSecretBox.Password = p?.AuthMode == AuthMode.ApiToken ? secret ?? "" : "";
        ErrorBar.IsOpen = false;

        if (p != null) _ = LoadRealmsAsync();
    }

    private void SetRealms(IEnumerable<AccessDomain> realms, string? select)
    {
        var list = realms.ToList();
        if (select != null && list.All(r => r.Realm != select))
            list.Add(new AccessDomain { Realm = select });
        RealmBox.ItemsSource = list;
        RealmBox.SelectedItem = list.FirstOrDefault(r => r.Realm == select)
                                ?? list.FirstOrDefault(r => r.Default)
                                ?? list.FirstOrDefault();
    }

    private string SelectedRealm => (RealmBox.SelectedItem as AccessDomain)?.Realm ?? "pam";

    private async Task LoadRealmsAsync()
    {
        if (!TryParseHost(out var host, out var port)) return;
        var pin = FindProfile(host, port)?.PinnedFingerprint;
        try
        {
            using var client = new ProxmoxClient(host, port, pin);
            client.RequestTimeout = TimeSpan.FromSeconds(5);
            var domains = await client.GetDomainsAsync();
            if (domains.Count > 0) SetRealms(domains, SelectedRealm);
        }
        catch (Exception ex)
        {
            // The realm list is a convenience; the certificate prompt comes on Connect.
            Log.Info($"Realms not loaded from {host}: {ex.Message}");
        }
    }

    private void HostBox_LostFocus(object sender, RoutedEventArgs e) => _ = LoadRealmsAsync();

    private async void DeleteServer_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } p) return;
        if (!await Dialogs.ConfirmAsync(XamlRoot, L.T("Удалить сервер?", "Remove server?"), L.T($"Сервер «{p.DisplayName}» будет удалён из списка вместе с сохранённым паролем.", $"Server \"{p.DisplayName}\" will be removed from the list together with the saved password."), L.T("Удалить", "Remove"), destructive: true))
            return;
        if (Session.Current?.Profile.Id == p.Id)
        {
            Session.Current.Client.Logout();
            Session.Current.Dispose();
            Session.Current = null;
        }
        SecretStore.Remove(p.Id);
        SettingsService.Current.Servers.Remove(p);
        if (SettingsService.Current.LastServerId == p.Id) SettingsService.Current.LastServerId = null;
        SettingsService.Save();
        FillForm(SettingsService.Current.Servers.OrderByDescending(s => s.LastUsed ?? DateTime.MinValue).FirstOrDefault());
        App.MainWindow.RefreshConnections();
    }

    private void AuthMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var token = AuthModeRadios.SelectedIndex == 1;
        PasswordPanel.Visibility = token ? Visibility.Collapsed : Visibility.Visible;
        TokenPanel.Visibility = token ? Visibility.Visible : Visibility.Collapsed;
        RememberBox.Content = token
            ? L.T("Запомнить секрет (хранится в диспетчере учётных данных Windows)", "Remember secret (stored in Windows Credential Manager)")
            : L.T("Запомнить пароль (хранится в диспетчере учётных данных Windows)", "Remember password (stored in Windows Credential Manager)");
    }

    private void Secret_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            e.Handled = true;
            Connect_Click(sender, e);
        }
    }

    private bool TryParseHost(out string host, out int port)
    {
        var text = HostBox.Text.Trim();
        port = double.IsNaN(PortBox.Value) ? 8006 : (int)PortBox.Value;
        host = "";
        if (text.Length == 0) return false;

        if (text.Contains("://", StringComparison.Ordinal))
        {
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return false;
            host = uri.Host.Trim('[', ']');
            if (!uri.IsDefaultPort) port = uri.Port;
            return true;
        }

        if (text.StartsWith('['))
        {
            var close = text.IndexOf(']');
            if (close < 0) return false;
            host = text[1..close];
            if (close + 2 < text.Length && text[close + 1] == ':' && int.TryParse(text[(close + 2)..], out var p6)) port = p6;
            return true;
        }

        var colon = text.IndexOf(':');
        if (colon > 0 && colon == text.LastIndexOf(':') && int.TryParse(text[(colon + 1)..].TrimEnd('/'), out var p))
        {
            host = text[..colon];
            port = p;
            return true;
        }

        host = text.TrimEnd('/');
        return true;
    }

    private static ServerProfile? FindProfile(string host, int port)
        => SettingsService.Current.Servers.FirstOrDefault(s =>
            string.Equals(s.Host, host, StringComparison.OrdinalIgnoreCase) && s.Port == port);

    private void ShowError(string message, InfoBarSeverity severity = InfoBarSeverity.Error)
    {
        ErrorBar.Severity = severity;
        ErrorBar.Title = severity == InfoBarSeverity.Error ? L.T("Не удалось подключиться", "Connection failed") : "";
        ErrorBar.Message = message;
        ErrorBar.IsOpen = true;
    }

    private void SetBusy(bool busy, string text = "")
    {
        _busy = busy;
        Busy.IsActive = busy;
        BusyText.Text = text;
        ConnectButton.IsEnabled = !busy;
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        ErrorBar.IsOpen = false;

        if (!TryParseHost(out var host, out var port))
        {
            ShowError(L.T("Укажите адрес сервера.", "Enter the server address."));
            return;
        }

        var useToken = AuthModeRadios.SelectedIndex == 1;
        var user = UserBox.Text.Trim();
        var realm = SelectedRealm;
        var password = PasswordBox.Password;
        var tokenId = TokenIdBox.Text.Trim();
        var secret = TokenSecretBox.Password;

        if (useToken && (tokenId.Length == 0 || !tokenId.Contains('!') || secret.Length == 0))
        {
            ShowError(L.T("Укажите ID токена в виде user@realm!имя и его секрет.", "Enter the token ID as user@realm!name and its secret."));
            return;
        }
        if (!useToken && (user.Length == 0 || password.Length == 0))
        {
            ShowError(L.T("Укажите пользователя и пароль.", "Enter user name and password."));
            return;
        }

        var profile = _selected is { } sel && string.Equals(sel.Host, host, StringComparison.OrdinalIgnoreCase) && sel.Port == port
            ? sel
            : FindProfile(host, port) ?? new ServerProfile { Host = host, Port = port };

        var client = new ProxmoxClient(host, port, profile.PinnedFingerprint);
        var ok = false;
        SetBusy(true, L.T("Подключение…", "Connecting…"));
        try
        {
            while (true)
            {
                try
                {
                    if (useToken)
                    {
                        await client.LoginWithApiTokenAsync(tokenId, secret);
                    }
                    else
                    {
                        var result = await client.LoginAsync(user, realm, password);
                        if (result.NeedsTfa && !await CompleteTfaAsync(client, result))
                            return;
                    }
                    break;
                }
                catch (CertificateNotTrustedException ce)
                {
                    SetBusy(true, L.T("Проверка сертификата…", "Checking the certificate…"));
                    if (!await AskTrustAsync(ce.Certificate, profile.PinnedFingerprint)) return;
                    client.PinnedFingerprint = ce.Certificate.Sha256Fingerprint;
                    profile.PinnedFingerprint = ce.Certificate.Sha256Fingerprint;
                    SetBusy(true, L.T("Подключение…", "Connecting…"));
                }
            }

            SetBusy(true, L.T("Загрузка данных…", "Loading data…"));
            var version = await client.GetVersionAsync();

            profile.Name = NameBox.Text.Trim();
            profile.AuthMode = useToken ? AuthMode.ApiToken : AuthMode.Ticket;
            if (useToken) profile.TokenId = tokenId;
            else
            {
                profile.Username = user.Contains('@') ? user[..user.IndexOf('@')] : user;
                profile.Realm = user.Contains('@') ? user[(user.IndexOf('@') + 1)..] : realm;
            }
            profile.RememberSecret = RememberBox.IsChecked == true;
            profile.LastUsed = DateTime.Now;
            if (!SettingsService.Current.Servers.Contains(profile)) SettingsService.Current.Servers.Add(profile);
            SettingsService.Current.LastServerId = profile.Id;
            SettingsService.Save();

            if (profile.RememberSecret) SecretStore.Save(profile.Id, useToken ? secret : password);
            else SecretStore.Remove(profile.Id);

            Session.Current?.Dispose();
            Session.Current = new Session(client, profile) { Version = version };
            // A PAM user has the same password over SSH; file transfers try it before asking.
            if (!useToken && profile.Realm == "pam") Session.Current.SshPassword = password;
            ok = true;
            Log.Info($"Connected to {host}:{port} as {client.Username}, PVE {version.Version}");
            App.MainWindow.RefreshConnections();
            App.MainWindow.NavigateToShell();
        }
        catch (Exception ex)
        {
            Log.Error($"Login to {host}:{port} failed", ex);
            ShowError(Dialogs.Describe(ex));
        }
        finally
        {
            if (!ok) client.Dispose();
            SetBusy(false);
        }
    }

    private async Task<bool> CompleteTfaAsync(ProxmoxClient client, LoginResult challenge)
    {
        if (!challenge.Totp && !challenge.Recovery && !challenge.Yubico)
        {
            ShowError(L.T("Для этой учётной записи настроен только WebAuthn/FIDO2. Такой второй фактор приложение пока не поддерживает: добавьте TOTP или войдите с API-токеном.", "Only WebAuthn/FIDO2 is configured for this account. The app does not support this second factor yet: add TOTP or sign in with an API token."));
            return false;
        }

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var kinds = new List<(string Kind, string Title)>();
            if (challenge.Totp) kinds.Add(("totp", L.T("Код из приложения (TOTP)", "Authenticator app code (TOTP)")));
            if (challenge.Yubico) kinds.Add(("yubico", "Yubico OTP"));
            if (challenge.Recovery) kinds.Add(("recovery", L.T("Код восстановления", "Recovery key")));

            var radios = new RadioButtons { ItemsSource = kinds.Select(k => k.Title).ToList(), SelectedIndex = 0 };
            var code = new TextBox { Header = L.T("Код", "Code"), PlaceholderText = "123456" };
            var panel = new StackPanel { Spacing = 12, MinWidth = 320 };
            if (attempt > 0)
                panel.Children.Add(new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Error, Message = L.T("Неверный код, попробуйте ещё раз.", "Wrong code, try again.") });
            panel.Children.Add(new TextBlock { Text = L.T("Для этой учётной записи включена двухфакторная аутентификация.", "Two-factor authentication is enabled for this account."), TextWrapping = TextWrapping.Wrap });
            if (kinds.Count > 1) panel.Children.Add(radios);
            panel.Children.Add(code);

            var dialog = new ContentDialog
            {
                Title = L.T("Второй фактор", "Second factor"),
                Content = panel,
                PrimaryButtonText = L.T("Войти", "Sign in"),
                CloseButtonText = L.T("Отмена", "Cancel"),
                DefaultButton = ContentDialogButton.Primary,
            };
            dialog.Opened += (_, _) => code.Focus(FocusState.Programmatic);

            if (await Dialogs.ShowAsync(dialog, XamlRoot) != ContentDialogResult.Primary) return false;

            var kind = kinds[Math.Max(0, radios.SelectedIndex)].Kind;
            try
            {
                var result = await client.CompleteTfaAsync(kind, code.Text);
                if (!result.NeedsTfa) return true;
            }
            catch (ProxmoxApiException ex) when (ex.IsUnauthorized)
            {
                // Wrong code: the challenge ticket stays valid, ask again.
            }
        }

        ShowError(L.T("Слишком много неверных кодов.", "Too many wrong codes."));
        return false;
    }

    private async Task<bool> AskTrustAsync(ServerCertificateInfo cert, string? previousPin)
    {
        var panel = new StackPanel { Spacing = 10, MaxWidth = 520 };
        if (previousPin != null)
        {
            panel.Children.Add(new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = InfoBarSeverity.Warning,
                Title = L.T("Сертификат изменился", "Certificate changed"),
                Message = L.T("Сервер предъявил не тот сертификат, которому вы доверяли раньше. Если вы его не меняли, это может быть перехват соединения.", "The server presented a different certificate from the one you trusted before. If you did not change it, the connection may be intercepted."),
            });
        }
        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = L.T("Windows не доверяет сертификату сервера. Обычно это самоподписанный сертификат Proxmox. ", "Windows does not trust the server certificate. Usually this is the self-signed Proxmox certificate.")
                 + L.T("Сверьте отпечаток SHA-256 с указанным в Proxmox: Узел → Система → Сертификаты.", "Compare the SHA-256 fingerprint with the one in Proxmox: Node → System → Certificates."),
        });

        void Row(string label, string value, bool mono = false)
        {
            panel.Children.Add(new TextBlock { Text = label, Style = (Style)Application.Current.Resources["LabelTextStyle"] });
            var tb = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            if (mono) tb.FontFamily = (Microsoft.UI.Xaml.Media.FontFamily)Application.Current.Resources["MonoFontFamily"];
            panel.Children.Add(tb);
        }

        Row(L.T("Субъект", "Subject"), cert.Subject);
        Row(L.T("Издатель", "Issuer"), cert.Issuer);
        Row(L.T("Действителен", "Valid"), L.T($"с {cert.NotBefore:dd.MM.yyyy} по {cert.NotAfter:dd.MM.yyyy}", $"from {cert.NotBefore:yyyy-MM-dd} to {cert.NotAfter:yyyy-MM-dd}"));
        Row(L.T("Отпечаток SHA-256", "SHA-256 fingerprint"), cert.Sha256Fingerprint, mono: true);

        var dialog = new ContentDialog
        {
            Title = L.T("Недоверенный сертификат", "Untrusted certificate"),
            Content = new ScrollViewer { Content = panel },
            PrimaryButtonText = L.T("Доверять этому сертификату", "Trust this certificate"),
            CloseButtonText = L.T("Отмена", "Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        return await Dialogs.ShowAsync(dialog, XamlRoot) == ContentDialogResult.Primary;
    }
}
