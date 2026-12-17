using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using UProx.Core;
using UProx.Core.Vnc;
using UProx.Localization;
using UProx.Services;
using Windows.System;

namespace UProx.Views;

/// <summary>Console without a browser: Proxmox VNC proxy + built-in RFB client.</summary>
public sealed partial class VncConsoleView : UserControl, IConsoleSurface
{
    private readonly ProxmoxClient _client;
    private readonly ConsoleTarget _target;
    private readonly Image _image = new() { Stretch = Stretch.Fill };
    private readonly Viewbox _viewbox;
    private readonly ProgressRing _ring = new() { IsActive = true, Width = 40, Height = 40 };
    private readonly InfoBar _info = new() { IsOpen = false, Margin = new Thickness(16), VerticalAlignment = VerticalAlignment.Top };
    private readonly Dictionary<VirtualKey, uint> _pressed = new();
    private readonly CancellationTokenSource _cts = new();
    private RfbClient? _rfb;
    private WriteableBitmap? _bitmap;
    private int _renderPending;
    private byte _buttons;
    private bool _closed;

    public event EventHandler<string>? TitleChanged;

    public VncConsoleView(ProxmoxClient client, ConsoleTarget target)
    {
        _client = client;
        _target = target;
        IsTabStop = true;
        UseSystemFocusVisuals = false;
        TabFocusNavigation = KeyboardNavigationMode.Cycle;

        _viewbox = new Viewbox { Child = _image, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
        var grid = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Black) };
        grid.Children.Add(_viewbox);
        grid.Children.Add(_ring);
        grid.Children.Add(_info);
        Content = grid;

        _image.PointerMoved += (_, e) => OnPointer(e, 0);
        _image.PointerPressed += (_, e) => OnPointer(e, 1);
        _image.PointerReleased += (_, e) => OnPointer(e, 2);
        _image.PointerWheelChanged += OnWheel;
        grid.PointerPressed += (_, _) => Focus(FocusState.Pointer);
        LostFocus += (_, _) => ReleaseAllKeys();
        Loaded += (_, _) => Focus(FocusState.Programmatic);

        _ = ConnectAsync();
    }

    private async Task ConnectAsync()
    {
        try
        {
            var info = await _client.StartVncProxyAsync(_target.Node, _target.Kind, _target.VmId, _cts.Token, _target.Command);
            var ws = await _client.OpenVncWebSocketAsync(info, _cts.Token);
            var rfb = new RfbClient(ws);
            rfb.Resized += (_, _) => ScheduleRender();
            rfb.FrameUpdated += (_, _) => ScheduleRender();
            rfb.Closed += (_, ex) => DispatcherQueue.TryEnqueue(() => OnClosed(ex));
            // Set before the handshake: the first frame can arrive before StartAsync returns.
            // Input sent meanwhile only waits in the queue until the connection is ready.
            _rfb = rfb;
            try
            {
                await rfb.StartAsync(info.User, info.VncPassword, _cts.Token);
            }
            catch
            {
                _rfb = null;
                await rfb.DisposeAsync();
                throw;
            }
            if (_closed) return;
            _ring.IsActive = false;
            _ring.Visibility = Visibility.Collapsed;
            if (!string.IsNullOrWhiteSpace(rfb.DesktopName)) TitleChanged?.Invoke(this, rfb.DesktopName);
            Focus(FocusState.Programmatic);
        }
        catch (OperationCanceledException) when (_closed)
        {
        }
        catch (Exception ex)
        {
            if (_closed) return;
            Log.Error("VNC console failed", ex);
            ShowError(L.T("Не удалось подключиться к консоли", "Cannot connect to the console"),
                ex is RfbAuthException ? L.T("Сервер отклонил пароль VNC. ", "The server rejected the VNC password. ") + ex.Message : Helpers.Dialogs.Describe(ex));
        }
    }

    private void OnClosed(Exception? ex)
    {
        if (_closed) return;
        ReleaseAllKeys();
        ShowError(L.T("Консоль отключена", "Console disconnected"),
            ex is null
                ? L.T("Сервер закрыл соединение (например, гостевая система выключена). Нажмите «Переподключить».", "The server closed the connection (for example, the guest was shut down). Click Reconnect.")
                : ex.Message);
    }

    private void ShowError(string title, string message)
    {
        _ring.IsActive = false;
        _ring.Visibility = Visibility.Collapsed;
        _info.Severity = InfoBarSeverity.Warning;
        _info.Title = title;
        _info.Message = message;
        _info.IsOpen = true;
    }

    public void Close()
    {
        if (_closed) return;
        _closed = true;
        _cts.Cancel();
        var rfb = _rfb;
        _rfb = null;
        if (rfb != null) _ = rfb.DisposeAsync().AsTask();
    }

    #region Rendering

    private void ScheduleRender()
    {
        if (Interlocked.Exchange(ref _renderPending, 1) == 1) return;
        DispatcherQueue.TryEnqueue(Render);
    }

    private void Render()
    {
        Interlocked.Exchange(ref _renderPending, 0);
        var rfb = _rfb;
        if (rfb is null || rfb.Width == 0 || rfb.Height == 0) return;
        lock (rfb.SyncRoot)
        {
            if (_bitmap is null || _bitmap.PixelWidth != rfb.Width || _bitmap.PixelHeight != rfb.Height)
            {
                _bitmap = new WriteableBitmap(rfb.Width, rfb.Height);
                _image.Source = _bitmap;
                _image.Width = rfb.Width;
                _image.Height = rfb.Height;
            }
            using var stream = _bitmap.PixelBuffer.AsStream();
            stream.Write(rfb.Framebuffer, 0, Math.Min(rfb.Framebuffer.Length, (int)_bitmap.PixelBuffer.Capacity));
        }
        _bitmap.Invalidate();
    }

    #endregion

    #region Mouse

    /// <param name="phase">0 move, 1 press, 2 release.</param>
    private void OnPointer(PointerRoutedEventArgs e, int phase)
    {
        if (_rfb is null) return;
        var p = e.GetCurrentPoint(_image);
        var props = p.Properties;
        byte buttons = 0;
        if (props.IsLeftButtonPressed) buttons |= 1;
        if (props.IsMiddleButtonPressed) buttons |= 2;
        if (props.IsRightButtonPressed) buttons |= 4;
        _buttons = buttons;
        _rfb.SendPointer((int)p.Position.X, (int)p.Position.Y, buttons);
        if (phase == 1)
        {
            Focus(FocusState.Pointer);
            _image.CapturePointer(e.Pointer);
        }
        else if (phase == 2 && buttons == 0)
        {
            _image.ReleasePointerCapture(e.Pointer);
        }
        e.Handled = true;
    }

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        if (_rfb is null) return;
        var p = e.GetCurrentPoint(_image);
        var delta = p.Properties.MouseWheelDelta;
        if (delta == 0) return;
        byte wheel = (byte)(delta > 0 ? 8 : 16);
        int x = (int)p.Position.X, y = (int)p.Position.Y;
        for (var i = 0; i < Math.Max(1, Math.Abs(delta) / 120); i++)
        {
            _rfb.SendPointer(x, y, (byte)(_buttons | wheel));
            _rfb.SendPointer(x, y, _buttons);
        }
        e.Handled = true;
    }

    #endregion

    #region Keyboard

    protected override void OnPreviewKeyDown(KeyRoutedEventArgs e)
    {
        // Every key, Tab and arrows included, goes to the remote machine.
        e.Handled = true;
        if (_rfb is null) return;
        var keysym = KeyMap.ToKeysym(e.Key, e.KeyStatus);
        if (keysym == 0) return;
        _pressed[e.Key] = keysym;
        _rfb.SendKey(keysym, true);
    }

    protected override void OnPreviewKeyUp(KeyRoutedEventArgs e)
    {
        e.Handled = true;
        if (_rfb is null) return;
        if (_pressed.Remove(e.Key, out var keysym)) _rfb.SendKey(keysym, false);
    }

    private void ReleaseAllKeys()
    {
        if (_rfb != null)
            foreach (var keysym in _pressed.Values) _rfb.SendKey(keysym, false);
        _pressed.Clear();
    }

    public void SendCtrlAltDel()
    {
        if (_rfb is null) return;
        uint[] keys = { 0xffe3, 0xffe9, 0xffff };
        foreach (var k in keys) _rfb.SendKey(k, true);
        foreach (var k in keys.Reverse()) _rfb.SendKey(k, false);
        Focus(FocusState.Programmatic);
    }

    /// <summary>Types text as key presses (the remote side has no shared clipboard).</summary>
    public void TypeText(string text)
    {
        if (_rfb is null) return;
        foreach (var ch in text.Take(20000))
        {
            uint keysym = ch switch
            {
                '\r' => 0,
                '\n' => 0xff0d,
                '\t' => 0xff09,
                _ when ch < 0x20 => 0,
                _ when ch < 0x100 => ch,
                _ => 0x01000000u | ch,
            };
            if (keysym == 0) continue;
            _rfb.SendKey(keysym, true);
            _rfb.SendKey(keysym, false);
        }
        Focus(FocusState.Programmatic);
    }

    #endregion
}

/// <summary>Windows virtual keys to X11 keysyms.</summary>
internal static partial class KeyMap
{
    private static readonly Dictionary<VirtualKey, uint> Special = new()
    {
        [VirtualKey.Back] = 0xff08, [VirtualKey.Tab] = 0xff09, [VirtualKey.Enter] = 0xff0d, [VirtualKey.Escape] = 0xff1b,
        [VirtualKey.Insert] = 0xff63, [VirtualKey.Delete] = 0xffff, [VirtualKey.Home] = 0xff50, [VirtualKey.End] = 0xff57,
        [VirtualKey.PageUp] = 0xff55, [VirtualKey.PageDown] = 0xff56, [VirtualKey.Left] = 0xff51, [VirtualKey.Up] = 0xff52,
        [VirtualKey.Right] = 0xff53, [VirtualKey.Down] = 0xff54, [VirtualKey.CapitalLock] = 0xffe5,
        [VirtualKey.NumberKeyLock] = 0xff7f, [VirtualKey.Scroll] = 0xff14, [VirtualKey.Pause] = 0xff13,
        [VirtualKey.Snapshot] = 0xff61, [VirtualKey.Application] = 0xff67, [VirtualKey.Space] = 0x20,
        [VirtualKey.LeftShift] = 0xffe1, [VirtualKey.RightShift] = 0xffe2, [VirtualKey.LeftControl] = 0xffe3,
        [VirtualKey.RightControl] = 0xffe4, [VirtualKey.LeftMenu] = 0xffe9, [VirtualKey.RightMenu] = 0xffea,
        [VirtualKey.LeftWindows] = 0xffeb, [VirtualKey.RightWindows] = 0xffec,
        [VirtualKey.Multiply] = 0xffaa, [VirtualKey.Add] = 0xffab, [VirtualKey.Subtract] = 0xffad,
        [VirtualKey.Decimal] = 0xffae, [VirtualKey.Divide] = 0xffaf,
    };

    // US layout fallback for keys whose character is not Latin (e.g. a Cyrillic layout) or when Ctrl/Alt is held.
    private static readonly Dictionary<int, (char Normal, char Shifted)> UsOem = new()
    {
        [0xBA] = (';', ':'), [0xBB] = ('=', '+'), [0xBC] = (',', '<'), [0xBD] = ('-', '_'), [0xBE] = ('.', '>'),
        [0xBF] = ('/', '?'), [0xC0] = ('`', '~'), [0xDB] = ('[', '{'), [0xDC] = ('\\', '|'), [0xDD] = (']', '}'), [0xDE] = ('\'', '"'),
    };
    private const string ShiftedDigits = ")!@#$%^&*(";

    public static uint ToKeysym(VirtualKey key, Windows.UI.Core.CorePhysicalKeyStatus status)
    {
        switch (key)
        {
            case VirtualKey.Shift:
                return status.ScanCode == 0x36 ? 0xffe2u : 0xffe1u;
            case VirtualKey.Control:
                return status.IsExtendedKey ? 0xffe4u : 0xffe3u;
            case VirtualKey.Menu:
                return status.IsExtendedKey ? 0xffeau : 0xffe9u;
        }
        if (key >= VirtualKey.F1 && key <= VirtualKey.F24) return 0xffbeu + (uint)(key - VirtualKey.F1);
        if (key >= VirtualKey.NumberPad0 && key <= VirtualKey.NumberPad9) return 0xffb0u + (uint)(key - VirtualKey.NumberPad0);
        if (key == VirtualKey.Enter && status.IsExtendedKey) return 0xff8d; // keypad Enter
        if (Special.TryGetValue(key, out var ks)) return ks;

        var state = new byte[256];
        GetKeyboardState(state);
        bool shift = (state[0x10] & 0x80) != 0, ctrl = (state[0x11] & 0x80) != 0, alt = (state[0x12] & 0x80) != 0;
        bool caps = (state[0x14] & 1) != 0;

        if (!ctrl && !alt)
        {
            var buf = new char[8];
            var n = ToUnicodeEx((uint)key, status.ScanCode, state, buf, buf.Length, 4, GetKeyboardLayout(0));
            if (n == 1 && buf[0] >= 0x20 && buf[0] < 0x100) return buf[0];
        }
        return UsKeysym((int)key, shift, caps);
    }

    private static uint UsKeysym(int vk, bool shift, bool caps)
    {
        if (vk >= 'A' && vk <= 'Z') return (uint)(shift ^ caps ? vk : vk + 32);
        if (vk >= '0' && vk <= '9') return shift ? ShiftedDigits[vk - '0'] : (uint)vk;
        if (UsOem.TryGetValue(vk, out var c)) return shift ? c.Shifted : c.Normal;
        return 0;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetKeyboardState([Out] byte[] state);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetKeyboardLayout(uint threadId);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int ToUnicodeEx(uint vk, uint scanCode, byte[] state, [Out] char[] buf, int bufSize, uint flags, IntPtr hkl);
}
