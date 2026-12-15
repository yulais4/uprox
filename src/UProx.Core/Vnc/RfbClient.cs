using System.Buffers.Binary;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;

namespace UProx.Core.Vnc;

/// <summary>
/// Minimal VNC (RFB 3.8) client over a WebSocket, used for the Proxmox console without a browser.
/// Supports VNC password auth, VeNCrypt Plain (vncterm) and no auth; Raw, CopyRect and Hextile encodings
/// plus the DesktopSize pseudo-encoding. The framebuffer is 32-bit BGRA, ready for a WriteableBitmap.
/// </summary>
public sealed class RfbClient : IAsyncDisposable
{
    private const int EncRaw = 0, EncCopyRect = 1, EncHextile = 5, EncDesktopSize = -223, EncLastRect = -224;

    private readonly WebSocket _ws;
    private readonly WsReader _in;
    private readonly Channel<byte[]> _out = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _cts = new();
    private Task? _sendLoop, _receiveLoop;

    /// <summary>Framebuffer pixels, BGRA, row stride = Width * 4. Lock <see cref="SyncRoot"/> while reading.</summary>
    public byte[] Framebuffer { get; private set; } = Array.Empty<byte>();
    public int Width { get; private set; }
    public int Height { get; private set; }
    public string DesktopName { get; private set; } = "";
    public object SyncRoot { get; } = new();

    /// <summary>A framebuffer update has been applied (raised on a background thread).</summary>
    public event EventHandler? FrameUpdated;
    /// <summary>The remote desktop changed its size (raised on a background thread, before FrameUpdated).</summary>
    public event EventHandler? Resized;
    public event EventHandler? Bell;
    /// <summary>The connection ended; the argument is the error, or null for a normal close.</summary>
    public event EventHandler<Exception?>? Closed;

    public RfbClient(WebSocket ws)
    {
        _ws = ws;
        _in = new WsReader(ws);
    }

    /// <summary>Performs the handshake and starts the receive loop.</summary>
    public async Task StartAsync(string? username, string? password, CancellationToken ct = default)
    {
        await HandshakeAsync(username, password, ct).ConfigureAwait(false);
        _sendLoop = Task.Run(SendLoopAsync);
        _receiveLoop = Task.Run(ReceiveLoopAsync);
    }

    #region Handshake

    private async Task HandshakeAsync(string? username, string? password, CancellationToken ct)
    {
        var version = Encoding.ASCII.GetString(await _in.ReadAsync(12, ct).ConfigureAwait(false));
        if (!version.StartsWith("RFB ", StringComparison.Ordinal)) throw new RfbException("Not a VNC server: " + version.Trim());
        var minor = int.TryParse(version.AsSpan(8, 3), out var m) ? m : 3;
        var v33 = minor < 7;
        await SendRawAsync(Encoding.ASCII.GetBytes(v33 ? "RFB 003.003\n" : "RFB 003.008\n"), ct).ConfigureAwait(false);

        int type;
        if (v33)
        {
            type = (int)await ReadU32Async(ct).ConfigureAwait(false);
            if (type == 0) throw new RfbException(await ReadReasonAsync(ct).ConfigureAwait(false));
        }
        else
        {
            int count = await ReadU8Async(ct).ConfigureAwait(false);
            if (count == 0) throw new RfbException(await ReadReasonAsync(ct).ConfigureAwait(false));
            var types = await _in.ReadAsync(count, ct).ConfigureAwait(false);
            type = types.Contains((byte)19) ? 19 : types.Contains((byte)2) ? 2 : types.Contains((byte)1) ? 1 : -1;
            if (type < 0) throw new RfbException("Unsupported VNC security types: " + string.Join(",", types));
            await SendRawAsync(new[] { (byte)type }, ct).ConfigureAwait(false);
        }

        switch (type)
        {
            case 1:
                break;
            case 2:
                await VncAuthAsync(password, ct).ConfigureAwait(false);
                break;
            case 19:
                await VeNCryptAsync(username, password, ct).ConfigureAwait(false);
                break;
            default:
                throw new RfbException("Unsupported VNC security type " + type);
        }

        if (type != 1 || minor >= 8)
        {
            var result = await ReadU32Async(ct).ConfigureAwait(false);
            if (result != 0)
                throw new RfbAuthException(minor >= 8 ? await ReadReasonAsync(ct).ConfigureAwait(false) : "Authentication failed");
        }

        await SendRawAsync(new byte[] { 1 }, ct).ConfigureAwait(false); // ClientInit: shared

        var init = await _in.ReadAsync(24, ct).ConfigureAwait(false);
        var w = BinaryPrimitives.ReadUInt16BigEndian(init);
        var h = BinaryPrimitives.ReadUInt16BigEndian(init.AsSpan(2));
        var nameLen = BinaryPrimitives.ReadUInt32BigEndian(init.AsSpan(20));
        DesktopName = Encoding.UTF8.GetString(await _in.ReadAsync((int)Math.Min(nameLen, 4096), ct).ConfigureAwait(false));
        ResizeFramebuffer(w, h);

        // 32 bpp, little-endian, true colour, R at bits 16..23: bytes arrive as B, G, R, X.
        var pf = new byte[20];
        pf[0] = 0;
        pf[4] = 32; pf[5] = 24; pf[6] = 0; pf[7] = 1;
        BinaryPrimitives.WriteUInt16BigEndian(pf.AsSpan(8), 255);
        BinaryPrimitives.WriteUInt16BigEndian(pf.AsSpan(10), 255);
        BinaryPrimitives.WriteUInt16BigEndian(pf.AsSpan(12), 255);
        pf[14] = 16; pf[15] = 8; pf[16] = 0;
        await SendRawAsync(pf, ct).ConfigureAwait(false);

        int[] encodings = { EncCopyRect, EncHextile, EncRaw, EncDesktopSize, EncLastRect };
        var se = new byte[4 + encodings.Length * 4];
        se[0] = 2;
        BinaryPrimitives.WriteUInt16BigEndian(se.AsSpan(2), (ushort)encodings.Length);
        for (var i = 0; i < encodings.Length; i++) BinaryPrimitives.WriteInt32BigEndian(se.AsSpan(4 + i * 4), encodings[i]);
        await SendRawAsync(se, ct).ConfigureAwait(false);

        await SendRawAsync(UpdateRequest(false), ct).ConfigureAwait(false);
    }

    private async Task VncAuthAsync(string? password, CancellationToken ct)
    {
        var challenge = await _in.ReadAsync(16, ct).ConfigureAwait(false);
        await SendRawAsync(EncryptChallenge(challenge, password ?? ""), ct).ConfigureAwait(false);
    }

    /// <summary>VNC authentication: DES of the challenge with the bit-reversed password as the key.</summary>
    public static byte[] EncryptChallenge(byte[] challenge, string password)
    {
        var key = new byte[8];
        var pw = Encoding.Latin1.GetBytes(password);
        for (var i = 0; i < 8 && i < pw.Length; i++) key[i] = ReverseBits(pw[i]);
        using var des = DES.Create();
        des.Key = key;
        return des.EncryptEcb(challenge, PaddingMode.None);
    }

    private static byte ReverseBits(byte b)
    {
        byte r = 0;
        for (var i = 0; i < 8; i++)
        {
            r = (byte)((r << 1) | (b & 1));
            b >>= 1;
        }
        return r;
    }

    private async Task VeNCryptAsync(string? username, string? password, CancellationToken ct)
    {
        var ver = await _in.ReadAsync(2, ct).ConfigureAwait(false);
        if (ver[0] != 0 || ver[1] < 2) throw new RfbException($"Unsupported VeNCrypt version {ver[0]}.{ver[1]}");
        await SendRawAsync(new byte[] { 0, 2 }, ct).ConfigureAwait(false);
        if (await ReadU8Async(ct).ConfigureAwait(false) != 0) throw new RfbException("VeNCrypt version rejected");

        int count = await ReadU8Async(ct).ConfigureAwait(false);
        var subtypes = new List<uint>();
        for (var i = 0; i < count; i++) subtypes.Add(await ReadU32Async(ct).ConfigureAwait(false));

        uint chosen = subtypes.Contains(256u) ? 256u : subtypes.Contains(2u) ? 2u : subtypes.Contains(1u) ? 1u : 0u;
        if (chosen == 0) throw new RfbException("Only TLS VeNCrypt modes offered: " + string.Join(",", subtypes));
        var b = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, chosen);
        await SendRawAsync(b, ct).ConfigureAwait(false);

        if (chosen == 256)
        {
            var u = Encoding.UTF8.GetBytes(username ?? "");
            var p = Encoding.UTF8.GetBytes(password ?? "");
            var msg = new byte[8 + u.Length + p.Length];
            BinaryPrimitives.WriteUInt32BigEndian(msg, (uint)u.Length);
            BinaryPrimitives.WriteUInt32BigEndian(msg.AsSpan(4), (uint)p.Length);
            u.CopyTo(msg, 8);
            p.CopyTo(msg, 8 + u.Length);
            await SendRawAsync(msg, ct).ConfigureAwait(false);
        }
        else if (chosen == 2)
        {
            await VncAuthAsync(password, ct).ConfigureAwait(false);
        }
    }

    private async Task<string> ReadReasonAsync(CancellationToken ct)
    {
        var len = await ReadU32Async(ct).ConfigureAwait(false);
        return Encoding.UTF8.GetString(await _in.ReadAsync((int)Math.Min(len, 4096), ct).ConfigureAwait(false));
    }

    #endregion

    #region Receiving

    private async Task ReceiveLoopAsync()
    {
        Exception? error = null;
        try
        {
            var ct = _cts.Token;
            while (!ct.IsCancellationRequested)
            {
                var type = await ReadU8Async(ct).ConfigureAwait(false);
                switch (type)
                {
                    case 0:
                        await ReadFramebufferUpdateAsync(ct).ConfigureAwait(false);
                        FrameUpdated?.Invoke(this, EventArgs.Empty);
                        Enqueue(UpdateRequest(true));
                        break;
                    case 1:
                    {
                        var hdr = await _in.ReadAsync(5, ct).ConfigureAwait(false);
                        var n = BinaryPrimitives.ReadUInt16BigEndian(hdr.AsSpan(3));
                        await _in.ReadAsync(n * 6, ct).ConfigureAwait(false);
                        break;
                    }
                    case 2:
                        Bell?.Invoke(this, EventArgs.Empty);
                        break;
                    case 3:
                    {
                        await _in.ReadAsync(3, ct).ConfigureAwait(false);
                        var len = await ReadU32Async(ct).ConfigureAwait(false);
                        await _in.ReadAsync((int)Math.Min(len, 1 << 24), ct).ConfigureAwait(false);
                        break;
                    }
                    default:
                        throw new RfbException("Unknown VNC server message " + type);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (WebSocketException) when (_cts.IsCancellationRequested)
        {
        }
        catch (EndOfStreamException)
        {
            // Server closed the connection (guest stopped, console closed on the node).
        }
        catch (Exception ex)
        {
            error = ex;
        }
        _cts.Cancel();
        Closed?.Invoke(this, error);
    }

    private async Task ReadFramebufferUpdateAsync(CancellationToken ct)
    {
        var hdr = await _in.ReadAsync(3, ct).ConfigureAwait(false);
        int rects = BinaryPrimitives.ReadUInt16BigEndian(hdr.AsSpan(1));
        for (var i = 0; i < rects; i++)
        {
            var r = await _in.ReadAsync(12, ct).ConfigureAwait(false);
            int x = BinaryPrimitives.ReadUInt16BigEndian(r);
            int y = BinaryPrimitives.ReadUInt16BigEndian(r.AsSpan(2));
            int w = BinaryPrimitives.ReadUInt16BigEndian(r.AsSpan(4));
            int h = BinaryPrimitives.ReadUInt16BigEndian(r.AsSpan(6));
            var enc = BinaryPrimitives.ReadInt32BigEndian(r.AsSpan(8));
            switch (enc)
            {
                case EncRaw:
                {
                    var data = await _in.ReadAsync(w * h * 4, ct).ConfigureAwait(false);
                    lock (SyncRoot) BlitRaw(data, 0, x, y, w, h);
                    break;
                }
                case EncCopyRect:
                {
                    var src = await _in.ReadAsync(4, ct).ConfigureAwait(false);
                    int sx = BinaryPrimitives.ReadUInt16BigEndian(src), sy = BinaryPrimitives.ReadUInt16BigEndian(src.AsSpan(2));
                    lock (SyncRoot) CopyRect(sx, sy, x, y, w, h);
                    break;
                }
                case EncHextile:
                    await ReadHextileAsync(x, y, w, h, ct).ConfigureAwait(false);
                    break;
                case EncDesktopSize:
                    ResizeFramebuffer(w, h);
                    break;
                case EncLastRect:
                    return;
                default:
                    throw new RfbException("Unsupported VNC encoding " + enc);
            }
        }
    }

    private async Task ReadHextileAsync(int rx, int ry, int rw, int rh, CancellationToken ct)
    {
        uint bg = 0, fg = 0;
        for (var ty = ry; ty < ry + rh; ty += 16)
        {
            var th = Math.Min(16, ry + rh - ty);
            for (var tx = rx; tx < rx + rw; tx += 16)
            {
                var tw = Math.Min(16, rx + rw - tx);
                var flags = await ReadU8Async(ct).ConfigureAwait(false);
                if ((flags & 1) != 0)
                {
                    var data = await _in.ReadAsync(tw * th * 4, ct).ConfigureAwait(false);
                    lock (SyncRoot) BlitRaw(data, 0, tx, ty, tw, th);
                    continue;
                }
                if ((flags & 2) != 0) bg = await ReadPixelAsync(ct).ConfigureAwait(false);
                if ((flags & 4) != 0) fg = await ReadPixelAsync(ct).ConfigureAwait(false);
                lock (SyncRoot) Fill(tx, ty, tw, th, bg);
                if ((flags & 8) == 0) continue;
                int n = await ReadU8Async(ct).ConfigureAwait(false);
                var colored = (flags & 16) != 0;
                var sub = await _in.ReadAsync(n * (colored ? 6 : 2), ct).ConfigureAwait(false);
                lock (SyncRoot)
                {
                    var o = 0;
                    for (var s = 0; s < n; s++)
                    {
                        var color = fg;
                        if (colored)
                        {
                            color = BitConverter.ToUInt32(sub, o);
                            o += 4;
                        }
                        int xy = sub[o], wh = sub[o + 1];
                        o += 2;
                        Fill(tx + (xy >> 4), ty + (xy & 15), (wh >> 4) + 1, (wh & 15) + 1, color);
                    }
                }
            }
        }
    }

    private async Task<uint> ReadPixelAsync(CancellationToken ct) => BitConverter.ToUInt32(await _in.ReadAsync(4, ct).ConfigureAwait(false));

    private void ResizeFramebuffer(int w, int h)
    {
        lock (SyncRoot)
        {
            Width = w;
            Height = h;
            Framebuffer = new byte[w * h * 4];
            for (var i = 3; i < Framebuffer.Length; i += 4) Framebuffer[i] = 255;
        }
        Resized?.Invoke(this, EventArgs.Empty);
    }

    private void BlitRaw(byte[] data, int offset, int x, int y, int w, int h)
    {
        if (!Clip(ref x, ref y, ref w, ref h, out var skipX, out var skipY, out var srcW)) return;
        var fb = Framebuffer;
        for (var row = 0; row < h; row++)
        {
            var src = offset + ((row + skipY) * srcW + skipX) * 4;
            var dst = ((y + row) * Width + x) * 4;
            Buffer.BlockCopy(data, src, fb, dst, w * 4);
            for (var i = dst + 3; i < dst + w * 4; i += 4) fb[i] = 255;
        }
    }

    private void Fill(int x, int y, int w, int h, uint color)
    {
        if (!Clip(ref x, ref y, ref w, ref h, out _, out _, out _)) return;
        color |= 0xFF000000;
        var fb = Framebuffer;
        for (var row = 0; row < h; row++)
        {
            var span = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(fb.AsSpan(((y + row) * Width + x) * 4, w * 4));
            span.Fill(color);
        }
    }

    private void CopyRect(int sx, int sy, int x, int y, int w, int h)
    {
        if (sx + w > Width || sy + h > Height || x + w > Width || y + h > Height) return;
        var fb = Framebuffer;
        var tmp = new byte[w * h * 4];
        for (var row = 0; row < h; row++) Buffer.BlockCopy(fb, ((sy + row) * Width + sx) * 4, tmp, row * w * 4, w * 4);
        for (var row = 0; row < h; row++) Buffer.BlockCopy(tmp, row * w * 4, fb, ((y + row) * Width + x) * 4, w * 4);
    }

    /// <summary>Clips a rectangle to the framebuffer; returns false when nothing is left.</summary>
    private bool Clip(ref int x, ref int y, ref int w, ref int h, out int skipX, out int skipY, out int srcW)
    {
        srcW = w;
        skipX = skipY = 0;
        if (x < 0) { skipX = -x; w += x; x = 0; }
        if (y < 0) { skipY = -y; h += y; y = 0; }
        if (x + w > Width) w = Width - x;
        if (y + h > Height) h = Height - y;
        return w > 0 && h > 0;
    }

    #endregion

    #region Sending

    private byte[] UpdateRequest(bool incremental)
    {
        var b = new byte[10];
        b[0] = 3;
        b[1] = (byte)(incremental ? 1 : 0);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(6), (ushort)Width);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(8), (ushort)Height);
        return b;
    }

    /// <summary>Asks the server to resend the whole screen.</summary>
    public void RequestFullUpdate() => Enqueue(UpdateRequest(false));

    /// <summary>Sends a key event; <paramref name="keysym"/> is an X11 keysym.</summary>
    public void SendKey(uint keysym, bool down)
    {
        var b = new byte[8];
        b[0] = 4;
        b[1] = (byte)(down ? 1 : 0);
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(4), keysym);
        Enqueue(b);
    }

    /// <summary>Sends the pointer position in framebuffer coordinates; bit 0 = left, 1 = middle, 2 = right, 3/4 = wheel up/down.</summary>
    public void SendPointer(int x, int y, byte buttons)
    {
        var b = new byte[6];
        b[0] = 5;
        b[1] = buttons;
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(2), (ushort)Math.Clamp(x, 0, Math.Max(0, Width - 1)));
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(4), (ushort)Math.Clamp(y, 0, Math.Max(0, Height - 1)));
        Enqueue(b);
    }

    private void Enqueue(byte[] msg) => _out.Writer.TryWrite(msg);

    private Task SendRawAsync(byte[] data, CancellationToken ct)
        => _ws.SendAsync(data, WebSocketMessageType.Binary, true, ct);

    private async Task SendLoopAsync()
    {
        try
        {
            await foreach (var msg in _out.Reader.ReadAllAsync(_cts.Token).ConfigureAwait(false))
                await SendRawAsync(msg, _cts.Token).ConfigureAwait(false);
        }
        catch (Exception) when (_cts.IsCancellationRequested || _ws.State != WebSocketState.Open)
        {
        }
    }

    private async Task<byte> ReadU8Async(CancellationToken ct) => (await _in.ReadAsync(1, ct).ConfigureAwait(false))[0];

    private async Task<uint> ReadU32Async(CancellationToken ct) => BinaryPrimitives.ReadUInt32BigEndian(await _in.ReadAsync(4, ct).ConfigureAwait(false));

    #endregion

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _out.Writer.TryComplete();
        try
        {
            if (_ws.State == WebSocketState.Open)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // Closing a broken connection: nothing to do.
        }
        _ws.Dispose();
        if (_receiveLoop != null) await Task.WhenAny(_receiveLoop, Task.Delay(2000)).ConfigureAwait(false);
        _cts.Dispose();
    }

    /// <summary>Reads exact byte counts from WebSocket messages.</summary>
    private sealed class WsReader
    {
        private readonly WebSocket _ws;
        private readonly byte[] _buf = new byte[1 << 16];
        private int _pos, _len;

        public WsReader(WebSocket ws) => _ws = ws;

        public async Task<byte[]> ReadAsync(int count, CancellationToken ct)
        {
            var result = new byte[count];
            var filled = 0;
            while (filled < count)
            {
                if (_pos == _len)
                {
                    var r = await _ws.ReceiveAsync(_buf, ct).ConfigureAwait(false);
                    if (r.MessageType == WebSocketMessageType.Close) throw new EndOfStreamException();
                    _pos = 0;
                    _len = r.Count;
                    continue;
                }
                var n = Math.Min(count - filled, _len - _pos);
                Buffer.BlockCopy(_buf, _pos, result, filled, n);
                _pos += n;
                filled += n;
            }
            return result;
        }
    }
}

public class RfbException : Exception
{
    public RfbException(string message) : base(message) { }
}

public sealed class RfbAuthException : RfbException
{
    public RfbAuthException(string message) : base(message) { }
}
