using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;

namespace UProx.Services;

/// <summary>
/// Automatic disconnect (Settings → Connection): after N minutes without keyboard or mouse input
/// in UProx windows, and after N minutes in which the server did not answer.
/// </summary>
public static partial class SessionGuard
{
    private static DispatcherQueueTimer? _timer;
    private static Session? _session;
    private static DateTime _lastActivity;
    private static uint _lastInputTick;
    private static DateTime? _offlineSince;

    public static void Start(DispatcherQueue dq)
    {
        _timer = dq.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(5);
        _timer.Tick += (_, _) => Check();
        _timer.Start();
    }

    /// <summary>The server answered.</summary>
    public static void ReportOnline() => _offlineSince = null;

    /// <summary>The server did not answer; the offline time counts from the first failure.</summary>
    public static void ReportOffline()
    {
        if (ReferenceEquals(Session.Current, _session)) _offlineSince ??= DateTime.UtcNow;
    }

    /// <summary>Whole minutes left before the offline disconnect; null when it is turned off.</summary>
    public static int? OfflineMinutesLeft()
    {
        var limit = SettingsService.Current.OfflineDisconnectMinutes;
        if (limit <= 0) return null;
        var passed = _offlineSince is { } since ? DateTime.UtcNow - since : TimeSpan.Zero;
        return Math.Max(1, (int)Math.Ceiling(limit - passed.TotalMinutes));
    }

    private static void Check()
    {
        var session = Session.Current;
        var now = DateTime.UtcNow;
        if (!ReferenceEquals(session, _session))
        {
            // A new connection (or none): count from now.
            _session = session;
            _lastActivity = now;
            _offlineSince = null;
            UserInputInApp();
        }
        if (session is null) return;
        if (UserInputInApp()) _lastActivity = now;

        var s = SettingsService.Current;
        if (s.IdleDisconnectMinutes > 0 && now - _lastActivity >= TimeSpan.FromMinutes(s.IdleDisconnectMinutes))
        {
            Log.Info($"Disconnected after {s.IdleDisconnectMinutes} min without activity");
            App.MainWindow.EndSession(L.T($"Подключение закрыто: {s.IdleDisconnectMinutes} мин без действий. Войдите снова.",
                $"Disconnected after {s.IdleDisconnectMinutes} min of inactivity. Please log in again."), closeConsoles: true);
            return;
        }
        if (s.OfflineDisconnectMinutes > 0 && _offlineSince is { } since && now - since >= TimeSpan.FromMinutes(s.OfflineDisconnectMinutes))
        {
            Log.Info($"Disconnected: no answer from the server for {s.OfflineDisconnectMinutes} min");
            App.MainWindow.EndSession(L.T($"Подключение закрыто: сервер не отвечал {s.OfflineDisconnectMinutes} мин.",
                $"Disconnected: the server did not answer for {s.OfflineDisconnectMinutes} min."), closeConsoles: true);
        }
    }

    /// <summary>
    /// True when there was keyboard or mouse input since the last check and a UProx window
    /// (main window or a console window) is in front. Covers the web console too, whose input
    /// never reaches the XAML tree.
    /// </summary>
    private static bool UserInputInApp()
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        if (!GetLastInputInfo(ref info)) return false;
        var changed = info.Time != _lastInputTick;
        _lastInputTick = info.Time;
        if (!changed) return false;
        GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
        return pid == (uint)Environment.ProcessId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLastInputInfo(ref LastInputInfo info);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(IntPtr window, out uint processId);
}
