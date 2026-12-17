using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.Win32;

namespace UProx.Services;

/// <summary>A newer UProx release from GitHub.</summary>
public sealed record UpdateRelease(Version Version, string Notes, string PageUrl, string? AssetName, string? AssetUrl, string? Sha256);

/// <summary>How this copy of UProx was installed, which decides how it is updated.</summary>
public enum InstallKind
{
    /// <summary>Not an installed copy (a build folder, an unpacked MSI): the update opens the release page.</summary>
    None,
    /// <summary>MSI "just me": no administrator rights needed.</summary>
    PerUser,
    /// <summary>MSI "all users": the installer asks for administrator rights.</summary>
    PerMachine,
    /// <summary>Portable ZIP: the files next to UProx.exe are replaced.</summary>
    Portable,
}

/// <summary>
/// Update check against the latest GitHub release, download with a SHA-256 check (GitHub gives the digest of
/// every release file) and installation after UProx exits. Mode and interval come from the settings:
/// <see cref="AppSettings.UpdateMode"/> "off", "notify" (default) or "auto" (download in the background and
/// install when UProx closes), <see cref="AppSettings.UpdateCheckHours"/>.
/// Test hooks: UPROX_UPDATE_URL replaces the GitHub API address, UPROX_UPDATE_NORELAUNCH=1 keeps UProx closed
/// after the update.
/// </summary>
public static class Updates
{
    private const string GitHubApi = "https://api.github.com/repos/yulais4/uprox/releases/latest";
    public const string ReleasesPage = "https://github.com/yulais4/uprox/releases/latest";
    public static readonly int[] IntervalHours = { 1, 3, 6, 12, 24, 72, 168 };

    // Before Http: its User-Agent uses the version.
    public static Version Current { get; } = typeof(App).Assembly.GetName().Version is { } v
        ? new Version(v.Major, v.Minor, Math.Max(v.Build, 0))
        : new Version(0, 0, 0);

    public static InstallKind Kind { get; } = DetectKind();

    private static readonly HttpClient Http = CreateClient();
    private static DispatcherQueueTimer? _timer;
    private static Task<string>? _download;

    /// <summary>The newer release found by the last check, or null.</summary>
    public static UpdateRelease? Available { get; private set; }

    /// <summary>Verified file of <see cref="Available"/> ready to install, or null.</summary>
    public static string? Downloaded { get; private set; }

    public static bool Checking { get; private set; }
    public static string? LastError { get; private set; }

    /// <summary>Raised on the UI thread when a check or a download finishes.</summary>
    public static event Action? Changed;

    private static string ResultFile => Path.Combine(AppPaths.DataDir, "update-result.txt");
    private static string WorkDir => Path.Combine(Path.GetTempPath(), "UProx-update");
    private static string MsiLog => Path.Combine(WorkDir, "install.log");

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        // GitHub refuses API requests without a User-Agent.
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"UProx/{Current}");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return http;
    }

    /// <summary>Starts the periodic check: shortly after start, then every <see cref="AppSettings.UpdateCheckHours"/>.</summary>
    public static void Start(DispatcherQueue dispatcher)
    {
        _timer = dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(15);
        _timer.Tick += async (t, _) =>
        {
            t.Interval = TimeSpan.FromMinutes(5);
            if (IsDue()) await CheckAsync();
        };
        _timer.Start();
    }

    private static bool IsDue()
    {
        var s = SettingsService.Current;
        if (s.UpdateMode == "off") return false;
        return s.UpdateLastCheck is not { } last || DateTime.UtcNow - last >= TimeSpan.FromHours(Math.Max(1, s.UpdateCheckHours));
    }

    /// <summary>Asks GitHub for the latest release. Errors are kept in <see cref="LastError"/>, not thrown.</summary>
    public static async Task CheckAsync()
    {
        if (Checking) return;
        Checking = true;
        Changed?.Invoke();
        try
        {
            var url = Environment.GetEnvironmentVariable("UPROX_UPDATE_URL") is { Length: > 0 } custom ? custom : GitHubApi;
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
            var release = Parse(doc.RootElement);
            LastError = null;
            if (release is null || release.Version <= Current)
            {
                Available = null;
                Downloaded = null;
                _download = null;
            }
            else if (Available?.Version != release.Version)
            {
                Available = release;
                Downloaded = null;
                _download = null;
                Log.Info($"Update available: {release.Version}");
            }
            SettingsService.Current.UpdateLastCheck = DateTime.UtcNow;
            SettingsService.Save();
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Log.Info($"Update check failed: {ex.Message}");
        }
        finally
        {
            Checking = false;
        }
        Changed?.Invoke();

        // "auto": the file is fetched now and installed when UProx closes.
        if (Available != null && Downloaded is null && Kind != InstallKind.None && SettingsService.Current.UpdateMode == "auto")
        {
            try
            {
                await DownloadAsync(null);
                Changed?.Invoke();
            }
            catch (Exception ex)
            {
                Log.Error("Update download failed", ex);
            }
        }
    }

    private static UpdateRelease? Parse(JsonElement r)
    {
        if (r.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) return null;
        if (r.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True) return null;
        var tag = r.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var version)) return null;
        version = new Version(version.Major, version.Minor, Math.Max(version.Build, 0));

        var arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        var suffix = Kind == InstallKind.Portable ? $"-win-{arch}-portable.zip" : $"-win-{arch}.msi";
        string? name = null, assetUrl = null, sha = null;
        if (r.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in assets.EnumerateArray())
            {
                var n = a.TryGetProperty("name", out var nn) ? nn.GetString() : null;
                if (n is null || !n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
                name = n;
                assetUrl = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                if (a.TryGetProperty("digest", out var dg) && dg.GetString() is { } digest && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                    sha = digest[7..];
                break;
            }
        }
        return new UpdateRelease(
            version,
            r.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "",
            r.TryGetProperty("html_url", out var h) ? h.GetString() ?? ReleasesPage : ReleasesPage,
            name, assetUrl, sha);
    }

    /// <summary>
    /// Downloads the release file for this kind of install and checks its SHA-256; a portable archive is also
    /// unpacked. Returns the file (or the unpacked folder). One download at a time.
    /// </summary>
    public static Task<string> DownloadAsync(IProgress<double>? progress, CancellationToken ct = default)
    {
        if (Available is not { } release) throw new InvalidOperationException("No update available.");
        if (Downloaded != null) return Task.FromResult(Downloaded);
        return _download ??= Run();

        async Task<string> Run()
        {
            try
            {
                var path = await DownloadFileAsync(release, progress, ct);
                Downloaded = path;
                return path;
            }
            catch
            {
                _download = null;
                throw;
            }
        }
    }

    private static async Task<string> DownloadFileAsync(UpdateRelease release, IProgress<double>? progress, CancellationToken ct)
    {
        if (release.AssetUrl is null || release.AssetName is null)
            throw new InvalidOperationException(L.T("В выпуске нет файла для этой версии Windows.", "The release has no file for this Windows version."));

        Directory.CreateDirectory(WorkDir);
        var file = Path.Combine(WorkDir, Path.GetFileName(release.AssetName));
        using (var response = await Http.GetAsync(release.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? 0;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var input = await response.Content.ReadAsStreamAsync(ct))
            await using (var output = File.Create(file))
            {
                var buffer = new byte[81920];
                long done = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, ct)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                    hash.AppendData(buffer, 0, read);
                    done += read;
                    if (total > 0) progress?.Report((double)done / total);
                }
            }
            var actual = Convert.ToHexString(hash.GetHashAndReset());
            if (release.Sha256 is { } expected && !actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(file);
                throw new InvalidOperationException(L.T(
                    "Контрольная сумма скачанного файла не совпала с указанной на GitHub. Файл удалён.",
                    "The checksum of the downloaded file does not match the one on GitHub. The file was deleted."));
            }
            Log.Info($"Update {release.Version} downloaded: {file}, SHA-256 {actual}{(release.Sha256 is null ? " (no digest to compare)" : " (verified)")}");
        }

        if (Kind != InstallKind.Portable) return file;

        var unpacked = Path.Combine(WorkDir, "portable");
        if (Directory.Exists(unpacked)) Directory.Delete(unpacked, true);
        System.IO.Compression.ZipFile.ExtractToDirectory(file, unpacked);
        // The archive keeps everything in a UProx folder.
        var root = Path.Combine(unpacked, "UProx");
        return File.Exists(Path.Combine(root, "UProx.exe")) ? root : unpacked;
    }

    /// <summary>
    /// Starts a hidden helper that waits for UProx to exit, installs the downloaded update (msiexec with a progress
    /// window, or a file copy for the portable build), records the result and starts UProx again.
    /// The caller then closes UProx.
    /// </summary>
    public static void InstallAfterExit(bool relaunch)
    {
        if (Downloaded is not { } source || Available is not { } release) throw new InvalidOperationException("Nothing to install.");
        if (Environment.GetEnvironmentVariable("UPROX_UPDATE_NORELAUNCH") == "1") relaunch = false;

        var appDir = AppContext.BaseDirectory.TrimEnd('\\');
        var exe = Environment.ProcessPath ?? Path.Combine(appDir, "UProx.exe");
        Directory.CreateDirectory(AppPaths.DataDir);

        var script = new StringBuilder();
        script.AppendLine("$ErrorActionPreference = 'Stop'");
        script.AppendLine($"Wait-Process -Id {Environment.ProcessId} -ErrorAction SilentlyContinue");
        script.AppendLine("Start-Sleep -Milliseconds 700");
        script.AppendLine("$code = 0");
        script.AppendLine("try {");
        if (Kind == InstallKind.Portable)
        {
            // /E without /PURGE: the Data folder and anything else the user keeps there stays.
            script.AppendLine($"  $p = Start-Process -FilePath 'robocopy.exe' -ArgumentList '{Q($"\"{source}\" \"{appDir}\" /E /R:20 /W:1 /NFL /NDL /NJH /NJS /NP")}' -Wait -PassThru -WindowStyle Hidden");
            script.AppendLine("  $code = if ($p.ExitCode -lt 8) { 0 } else { $p.ExitCode }");
        }
        else
        {
            var scope = Kind == InstallKind.PerUser ? "ALLUSERS=2 MSIINSTALLPERUSER=1" : "ALLUSERS=1";
            var args = $"/i \"{source}\" /passive /norestart {scope} INSTALLFOLDER=\"{appDir}\" /l*v \"{MsiLog}\"";
            // "All users": the UAC prompt comes up front; a refusal throws and is recorded like a failed install.
            var elevate = Kind == InstallKind.PerMachine ? " -Verb RunAs" : "";
            script.AppendLine($"  $p = Start-Process -FilePath (Join-Path $env:SystemRoot 'System32\\msiexec.exe') -ArgumentList '{Q(args)}' -Wait -PassThru{elevate}");
            script.AppendLine("  $code = $p.ExitCode; if ($code -eq 3010) { $code = 0 }");
        }
        script.AppendLine("} catch { $code = 1602 }");
        script.AppendLine($"Set-Content -LiteralPath '{Q(ResultFile)}' -Value @('{release.Version}', \"$code\") -Encoding UTF8");
        if (relaunch) script.AppendLine($"Start-Process -FilePath '{Q(exe)}'");

        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script.ToString()));
        Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand {encoded}",
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetTempPath(),
        });
        Log.Info($"Installing update {release.Version} ({Kind}) after exit");
    }

    private static string Q(string s) => s.Replace("'", "''");

    /// <summary>The outcome of an update installed after the previous run: (version, success, message), once.</summary>
    public static (Version Version, bool Ok, string Message)? TakeLastResult()
    {
        try
        {
            if (!File.Exists(ResultFile)) return null;
            var lines = File.ReadAllLines(ResultFile);
            File.Delete(ResultFile);
            if (lines.Length < 2 || !Version.TryParse(lines[0].Trim(), out var version)) return null;
            var code = int.TryParse(lines[1].Trim(), out var c) ? c : -1;
            Log.Info($"Update {version} finished with code {code}");
            if (code == 0 && Current >= version)
            {
                try
                {
                    Directory.Delete(WorkDir, true);
                }
                catch
                {
                    // A leftover temporary folder is harmless.
                }
                return (version, true, L.T($"UProx обновлён до версии {version}.", $"UProx was updated to version {version}."));
            }
            var reason = code switch
            {
                0 => L.T($"файлы установлены, но запущена версия {Current}.", $"the files were installed, but version {Current} is running."),
                _ when Kind == InstallKind.Portable => L.T($"не удалось заменить файлы (код robocopy {code}).", $"the files could not be replaced (robocopy code {code})."),
                1602 or 1223 => L.T("установка отменена.", "the installation was cancelled."),
                1618 => L.T("уже идёт другая установка.", "another installation is in progress."),
                _ => L.T($"код {code}. Журнал установки: {MsiLog}", $"code {code}. Installer log: {MsiLog}"),
            };
            return (version, false, L.T($"Не удалось установить версию {version}: {reason}", $"Could not install version {version}: {reason}"));
        }
        catch (Exception ex)
        {
            Log.Error("Update result", ex);
            return null;
        }
    }

    /// <summary>
    /// Portable when the marker file is there; an MSI install when UProx runs from the folder the installer
    /// recorded (Software\UProx\InstallFolder, HKCU for "just me", HKLM for all users) or from the default folder
    /// of either scope; otherwise not an installed copy.
    /// </summary>
    private static InstallKind DetectKind()
    {
        if (AppPaths.IsPortable) return InstallKind.Portable;
        var dir = Normalize(AppContext.BaseDirectory);
        if (Same(Registered(Registry.CurrentUser), dir)) return InstallKind.PerUser;
        if (Same(Registered(Registry.LocalMachine), dir)) return InstallKind.PerMachine;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (Same(Path.Combine(local, "Programs", "UProx"), dir)) return InstallKind.PerUser;
        if (Same(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "UProx"), dir)) return InstallKind.PerMachine;
        return InstallKind.None;

        static string? Registered(RegistryKey hive)
        {
            try
            {
                using var key = hive.OpenSubKey(@"Software\UProx");
                return key?.GetValue("InstallFolder") as string;
            }
            catch
            {
                return null;
            }
        }

        static string Normalize(string p) => Path.GetFullPath(p).TrimEnd('\\');
        static bool Same(string? a, string b) => a is { Length: > 0 } && string.Equals(Normalize(a), b, StringComparison.OrdinalIgnoreCase);
    }
}
