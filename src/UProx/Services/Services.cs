using System.Text.Json;
using System.Text.Json.Serialization;
using UProx.Core;
using UProx.Core.Models;
using Windows.Security.Credentials;

namespace UProx.Services;

public static class AppPaths
{
    /// <summary>Marker file next to UProx.exe that turns on the portable mode.</summary>
    public const string PortableMarker = "UProx.portable";

    /// <summary>True when the data is kept next to the exe (portable build).</summary>
    public static bool IsPortable { get; } = File.Exists(Path.Combine(AppContext.BaseDirectory, PortableMarker));

    /// <summary>
    /// UPROX_DATA_DIR if set (testing); the Data folder next to the exe in the portable build;
    /// otherwise %LOCALAPPDATA%\UProx.
    /// </summary>
    public static string DataDir { get; } = Environment.GetEnvironmentVariable("UPROX_DATA_DIR") is { Length: > 0 } custom
        ? custom
        : IsPortable
            ? Path.Combine(AppContext.BaseDirectory, "Data")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UProx");

    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string LogFile => Path.Combine(DataDir, "uprox.log");
    public static string WebViewDataDir => Path.Combine(DataDir, "WebView2");
}

public static class Log
{
    private static readonly object Gate = new();

    public static void Info(string message) => Write("INFO", message, null);

    public static void Error(string message, Exception? ex) => Write("ERROR", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.DataDir);
                var fi = new FileInfo(AppPaths.LogFile);
                if (fi.Exists && fi.Length > 2 * 1024 * 1024)
                    File.Move(AppPaths.LogFile, AppPaths.LogFile + ".old", overwrite: true);
                File.AppendAllText(AppPaths.LogFile,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}{(ex is null ? "" : Environment.NewLine + ex)}{Environment.NewLine}");
            }
        }
        catch
        {
            // Logging must never break the app.
        }
    }
}

public sealed class ServerProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Host { get; set; } = "";
    public int Port { get; set; } = 8006;
    public AuthMode AuthMode { get; set; } = AuthMode.Ticket;
    public string Username { get; set; } = "root";
    public string Realm { get; set; } = "pam";
    public string? TokenId { get; set; }
    public string? PinnedFingerprint { get; set; }
    /// <summary>SSH user for file transfers (SFTP), "root" when not set.</summary>
    public string? SshUser { get; set; }
    public int SshPort { get; set; } = 22;
    /// <summary>Confirmed SSH host keys of the nodes: address -> "SHA256:...".</summary>
    public Dictionary<string, string> SshHostKeys { get; set; } = new();
    public bool RememberSecret { get; set; }
    public DateTime? LastUsed { get; set; }
    /// <summary>Folders of the tree and the guests in them; kept on this computer only (see <see cref="GuestFolders"/>).</summary>
    public List<GuestFolder> Folders { get; set; } = new();
    /// <summary>VMIDs in the Favorites folder. A favorite also stays in its own folder or node.</summary>
    public List<int> Favorites { get; set; } = new();
    public bool FavoritesCollapsed { get; set; }

    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Host : Name;

    [JsonIgnore]
    public string Subtitle => AuthMode == AuthMode.ApiToken
        ? L.T($"{Host}:{Port} · токен {TokenId}", $"{Host}:{Port} · token {TokenId}")
        : $"{Host}:{Port} · {Username}@{Realm}";
}

/// <summary>A folder of VMs and containers in the tree. A guest is in one folder at most.</summary>
public sealed class GuestFolder
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>Folder this one is in; null at the top of the tree.</summary>
    public string? ParentId { get; set; }
    public string Name { get; set; } = "";
    public bool Collapsed { get; set; }
    public List<int> Guests { get; set; } = new();
}

public sealed class AppSettings
{
    public List<ServerProfile> Servers { get; set; } = new();
    public string? LastServerId { get; set; }
    public int RefreshSeconds { get; set; } = 5;
    public bool PreferXtermForLxc { get; set; } = true;
    /// <summary>"auto" (WebView2 when installed, else built-in VNC) or "vnc".</summary>
    public string ConsoleMode { get; set; } = "auto";
    /// <summary>Guest order in the tree: "vmid", "name" or "type".</summary>
    public string TreeSort { get; set; } = "vmid";
    public bool TreeSortDescending { get; set; }
    public bool TasksPanelOpen { get; set; } = true;
    public double TreeWidth { get; set; } = 300;
    /// <summary>"system", "ru" or "en".</summary>
    public string Language { get; set; } = "system";
    /// <summary>Stamp of the installer's language choice already applied (see <see cref="InstallerChoices"/>).</summary>
    public string? InstallerLanguageStamp { get; set; }
    /// <summary>"system", "light" or "dark".</summary>
    public string Theme { get; set; } = "system";
    /// <summary>Disconnect after this many minutes without keyboard or mouse input in UProx windows; 0 = never.</summary>
    public int IdleDisconnectMinutes { get; set; }
    /// <summary>Disconnect when the server has not answered for this many minutes; 0 = keep retrying.</summary>
    public int OfflineDisconnectMinutes { get; set; }
    /// <summary>Tags in the tree: "server" (datacenter tag-style), "circle", "dense", "full" or "none".</summary>
    public string TreeTagShape { get; set; } = "server";
    /// <summary>Tag size in the tree: "small", "medium" or "large".</summary>
    public string TreeTagSize { get; set; } = "small";
    /// <summary>Tags left ("left") or right ("right") of the VMID and name in the tree.</summary>
    public string TreeTagPosition { get; set; } = "right";
    /// <summary>Updates: "off", "notify" (check and show a bar) or "auto" (also download and install when UProx closes).</summary>
    public string UpdateMode { get; set; } = "notify";
    /// <summary>Hours between update checks.</summary>
    public int UpdateCheckHours { get; set; } = 24;
    /// <summary>Last successful update check (UTC).</summary>
    public DateTime? UpdateLastCheck { get; set; }
    /// <summary>Version the user chose to skip: no bar for it, but newer ones show up.</summary>
    public string? UpdateSkippedVersion { get; set; }
}

/// <summary>
/// Choices made in the installer. The MSI writes the UProx language to HKCU (install just for me) or
/// HKLM (all users), <c>Software\UProx</c>: <c>Language</c> = system/ru/en and <c>LanguageStamp</c> = install time.
/// The choice is applied once per install, so changing the language in Settings later still sticks.
/// </summary>
public static class InstallerChoices
{
    public static void Apply()
    {
        if (AppPaths.IsPortable) return;
        try
        {
            foreach (var hive in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
            {
                using var key = hive.OpenSubKey(@"Software\UProx");
                if (key?.GetValue("Language") is not string lang || key.GetValue("LanguageStamp") is not string stamp) continue;
                if (lang is not ("system" or "ru" or "en")) return;
                var s = SettingsService.Current;
                if (s.InstallerLanguageStamp == stamp) return;
                s.Language = lang;
                s.InstallerLanguageStamp = stamp;
                SettingsService.Save();
                return;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Failed to read installer choices", ex);
        }
    }
}

public static class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static AppSettings Current { get; private set; } = Load();

    private static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.SettingsFile), JsonOptions) ?? new AppSettings();
        }
        catch (Exception ex)
        {
            Log.Error("Failed to load settings", ex);
        }
        return new AppSettings();
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            var tmp = AppPaths.SettingsFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Current, JsonOptions));
            File.Move(tmp, AppPaths.SettingsFile, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Error("Failed to save settings", ex);
        }
    }
}

/// <summary>Passwords and API token secrets live in the Windows Credential Locker, never in settings.json.</summary>
public static class SecretStore
{
    private const string Resource = "UProx";

    public static void Save(string profileId, string secret)
    {
        try
        {
            Remove(profileId);
            new PasswordVault().Add(new PasswordCredential(Resource, profileId, secret));
        }
        catch (Exception ex)
        {
            Log.Error("Failed to save secret", ex);
        }
    }

    public static string? Get(string profileId)
    {
        try
        {
            var cred = new PasswordVault().Retrieve(Resource, profileId);
            cred.RetrievePassword();
            return cred.Password;
        }
        catch
        {
            return null;
        }
    }

    public static void Remove(string profileId)
    {
        try
        {
            var vault = new PasswordVault();
            vault.Remove(vault.Retrieve(Resource, profileId));
        }
        catch
        {
            // Not stored.
        }
    }
}

/// <summary>The connection the user is logged in with.</summary>
public sealed class Session : IDisposable
{
    public static Session? Current { get; set; }

    public ProxmoxClient Client { get; }
    public ServerProfile Profile { get; }
    public VersionInfo? Version { get; set; }
    public IReadOnlyList<ClusterResource> Resources { get; private set; } = Array.Empty<ClusterResource>();

    /// <summary>datacenter.cfg tag-style (colours, shape, ordering); default until loaded.</summary>
    public TagStyle TagStyle { get; private set; } = TagStyle.Default;

    /// <summary>Changes whenever <see cref="TagStyle"/> changes, so views can redraw tags.</summary>
    public int TagStyleVersion { get; private set; }

    /// <summary>Coloured tags exist since Proxmox VE 7.3; older servers show plain tags.</summary>
    public bool TagColorsSupported => TagStyle.SupportedBy(Version?.Version);

    public void SetTagStyle(TagStyle style)
    {
        TagStyle = style;
        TagStyleVersion++;
    }

    /// <summary>Raised on the UI thread after every refresh of /cluster/resources.</summary>
    public event EventHandler? ResourcesUpdated;

    /// <summary>Raised when the app started a task, so the task list should refresh right away.</summary>
    public event EventHandler<string?>? TaskStarted;

    public Session(ProxmoxClient client, ServerProfile profile)
    {
        Client = client;
        Profile = profile;
    }

    public bool CanUseWebConsole => Client.Mode == AuthMode.Ticket;

    /// <summary>SSH password for file transfers, kept in memory only for this session.</summary>
    public string? SshPassword { get; set; }

    public void PublishResources(IReadOnlyList<ClusterResource> resources)
    {
        Resources = resources;
        ResourcesUpdated?.Invoke(this, EventArgs.Empty);
    }

    public ClusterResource? FindResource(string id) => Resources.FirstOrDefault(r => r.Id == id);

    public void NotifyTaskStarted(string? upid) => TaskStarted?.Invoke(this, upid);

    public void Dispose() => Client.Dispose();
}
