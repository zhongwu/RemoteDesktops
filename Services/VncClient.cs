using System.Buffers.Binary;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;

namespace RemoteDesktops.Services;

/// <summary>
/// Lightweight pure-C# RFB (VNC) 3.3 / 3.7 / 3.8 client supporting None, VNC Authentication (DES),
/// VeNCrypt 0.2 TLS (X509/TLS None, VncAuth, Plain), Raw / CopyRect / Zlib / ZRLE encodings,
/// clipboard sync, and mouse/keyboard forwarding.
///
/// Every connection attempt owns an isolated <see cref="Session"/>, so a stale receive loop from a
/// previous connection can never affect (or report on) a newer one. All outgoing messages go through a
/// single ordered writer, which makes the Send* methods synchronous, ordered and exception-safe.
/// </summary>
public sealed class VncClient : IDisposable
{
    private const int MaxServerNameLength = 1 << 20;          // 1 MB
    private const long MaxFramebufferBytes = 1L << 30;        // 1 GB
    public const int MaxClipboardBytes = 1 << 20;             // 1 MB
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(20);

    private sealed class Session
    {
        public required TcpClient Tcp { get; init; }
        public Stream? Stream { get; set; }
        public VncZlibInflater? ZlibInflater { get; set; }
        public VncZlibInflater? ZrleInflater { get; set; }
        public CancellationTokenSource Cts { get; } = new();
        public Channel<byte[]> Outbox { get; } =
            Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
        public volatile bool Ready;
        public volatile bool Suppress; // true when the user closed the session on purpose
        public int Width;
        public int Height;
    }

    private Session? _session;

    public int FramebufferWidth { get; private set; }
    public int FramebufferHeight { get; private set; }
    public string DesktopName { get; private set; } = string.Empty;
    public bool IsConnected => _session is { Ready: true };

    public event Action<int, int, string>? Connected;
    public event Action<int, int, int, int, byte[]>? FramebufferUpdated; // x, y, w, h, bgra32
    public event Action<int, int, int, int, int, int>? CopyRectReceived;  // srcX, srcY, dstX, dstY, w, h
    public event Action<string>? ServerClipboardReceived;
    public event Action<string>? Disconnected; // only raised for unexpected disconnects

    public async Task ConnectAsync(
        string host,
        int port,
        string? password,
        string? username = null,
        RemoteCertificateValidationCallback? tlsCertValidation = null,
        CancellationToken ct = default)
    {
        Disconnect();

        var session = new Session { Tcp = new TcpClient { NoDelay = true } };
        _session = session;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(session.Cts.Token, ct);
        timeout.CancelAfter(HandshakeTimeout);

        try
        {
            await session.Tcp.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false);
            session.Stream = session.Tcp.GetStream();
            await HandshakeAsync(session, host, username, password, tlsCertValidation, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested
                                                 && !session.Cts.IsCancellationRequested
                                                 && !ct.IsCancellationRequested)
        {
            Abort(session);
            throw new TimeoutException($"Timed out while connecting to {host}:{port}.");
        }
        catch
        {
            Abort(session);
            throw;
        }

        // The user may have disconnected while the handshake was in flight.
        if (!ReferenceEquals(_session, session) || session.Cts.IsCancellationRequested)
        {
            Abort(session);
            throw new OperationCanceledException();
        }

        FramebufferWidth = session.Width;
        FramebufferHeight = session.Height;
        session.Ready = true;

        Connected?.Invoke(session.Width, session.Height, DesktopName);

        _ = Task.Run(() => WriterLoopAsync(session));
        Enqueue(session, BuildUpdateRequest(false, 0, 0, session.Width, session.Height));
        _ = Task.Run(() => ReceiveLoopAsync(session));
    }

    // ------------------------------------------------------------------ handshake

    private async Task HandshakeAsync(
        Session s,
        string host,
        string? username,
        string? password,
        RemoteCertificateValidationCallback? tlsCertValidation,
        CancellationToken ct)
    {
        Stream stream = s.Stream!;

        // 1. ProtocolVersion ("RFB 003.008\n")
        byte[] versionBuf = await ReadExactAsync(stream, 12, ct).ConfigureAwait(false);
        string serverVersion = Encoding.ASCII.GetString(versionBuf);
        if (!serverVersion.StartsWith("RFB ", StringComparison.Ordinal))
            throw new InvalidOperationException("The remote port is not a VNC (RFB) server.");

        bool is38 = serverVersion.Contains("003.008", StringComparison.Ordinal);
        bool is37 = serverVersion.Contains("003.007", StringComparison.Ordinal);
        string clientVersion = is38 ? "RFB 003.008\n" : is37 ? "RFB 003.007\n" : "RFB 003.003\n";
        await WriteDirectAsync(stream, Encoding.ASCII.GetBytes(clientVersion), ct).ConfigureAwait(false);

        // 2. Security negotiation
        byte chosenSecurity;
        if (is38 || is37)
        {
            byte count = (await ReadExactAsync(stream, 1, ct).ConfigureAwait(false))[0];
            if (count == 0)
                throw new InvalidOperationException(
                    $"VNC connection refused: {await ReadReasonStringAsync(stream, ct).ConfigureAwait(false)}");

            byte[] types = await ReadExactAsync(stream, count, ct).ConfigureAwait(false);
            if (types.Contains((byte)19))
                chosenSecurity = 19; // VeNCrypt (TLS)
            else if (types.Contains((byte)1) && string.IsNullOrEmpty(password))
                chosenSecurity = 1; // None
            else if (types.Contains((byte)2))
                chosenSecurity = 2; // VNC Authentication
            else if (types.Contains((byte)1))
                chosenSecurity = 1;
            else
                throw new NotSupportedException(
                    $"Unsupported VNC security types offered by the server: {string.Join(", ", types)}");

            await WriteDirectAsync(stream, new[] { chosenSecurity }, ct).ConfigureAwait(false);
        }
        else
        {
            uint secType = BinaryPrimitives.ReadUInt32BigEndian(await ReadExactAsync(stream, 4, ct).ConfigureAwait(false));
            if (secType == 0)
                throw new InvalidOperationException(
                    $"VNC connection refused: {await ReadReasonStringAsync(stream, ct).ConfigureAwait(false)}");
            if (secType is not (1 or 2))
                throw new NotSupportedException($"Unsupported VNC 3.3 security type: {secType}");
            chosenSecurity = (byte)secType;
        }

        // 3. Authentication (classic VNC Auth or VeNCrypt 0.2)
        bool expectSecurityResult = is38 || chosenSecurity == 2;
        if (chosenSecurity == 2)
        {
            if (string.IsNullOrEmpty(password))
                throw new UnauthorizedAccessException("This VNC server requires a password.");

            byte[] challenge = await ReadExactAsync(stream, 16, ct).ConfigureAwait(false);
            await WriteDirectAsync(stream, EncryptVncChallenge(challenge, password), ct).ConfigureAwait(false);
        }
        else if (chosenSecurity == 19)
        {
            expectSecurityResult = await PerformVeNCryptAsync(s, host, username, password, tlsCertValidation, is38, ct)
                .ConfigureAwait(false);
            stream = s.Stream!; // refresh after possible TLS upgrade
        }

        // 4. SecurityResult (always in RFB 3.8; for 3.3/3.7 only when authentication was used)
        if (expectSecurityResult)
        {
            uint result = BinaryPrimitives.ReadUInt32BigEndian(await ReadExactAsync(stream, 4, ct).ConfigureAwait(false));
            if (result != 0)
            {
                string reason = is38
                    ? await ReadReasonStringAsync(stream, ct).ConfigureAwait(false)
                    : "Authentication failed";
                throw new UnauthorizedAccessException($"VNC authentication failed: {reason}");
            }
        }

        // 5. ClientInit (shared = 1)
        await WriteDirectAsync(stream, new byte[] { 1 }, ct).ConfigureAwait(false);

        // 6. ServerInit
        byte[] serverInit = await ReadExactAsync(stream, 24, ct).ConfigureAwait(false);
        s.Width = BinaryPrimitives.ReadUInt16BigEndian(serverInit.AsSpan(0, 2));
        s.Height = BinaryPrimitives.ReadUInt16BigEndian(serverInit.AsSpan(2, 2));
        if (s.Width == 0 || s.Height == 0 || (long)s.Width * s.Height * 4 > MaxFramebufferBytes)
            throw new InvalidDataException($"The server reported an invalid screen size ({s.Width}x{s.Height}).");

        uint nameLen = BinaryPrimitives.ReadUInt32BigEndian(serverInit.AsSpan(20, 4));
        if (nameLen > MaxServerNameLength)
            throw new InvalidDataException("The server sent an invalid desktop name.");
        DesktopName = nameLen > 0
            ? Encoding.UTF8.GetString(await ReadExactAsync(stream, (int)nameLen, ct).ConfigureAwait(false))
            : host;

        // 7. SetPixelFormat: 32-bit BGRA little-endian (matches WPF PixelFormats.Bgr32)
        byte[] setPixelFormat = new byte[20];
        setPixelFormat[0] = 0;  // SetPixelFormat
        setPixelFormat[4] = 32; // bits-per-pixel
        setPixelFormat[5] = 24; // depth
        setPixelFormat[6] = 0;  // little endian
        setPixelFormat[7] = 1;  // true colour
        BinaryPrimitives.WriteUInt16BigEndian(setPixelFormat.AsSpan(8, 2), 255);  // red-max
        BinaryPrimitives.WriteUInt16BigEndian(setPixelFormat.AsSpan(10, 2), 255); // green-max
        BinaryPrimitives.WriteUInt16BigEndian(setPixelFormat.AsSpan(12, 2), 255); // blue-max
        setPixelFormat[14] = 16; // red-shift
        setPixelFormat[15] = 8;  // green-shift
        setPixelFormat[16] = 0;  // blue-shift
        await WriteDirectAsync(stream, setPixelFormat, ct).ConfigureAwait(false);

        // 8. SetEncodings: CopyRect (1), ZRLE (16), Zlib (6), Raw (0)
        byte[] setEncodings = new byte[20];
        setEncodings[0] = 2;
        BinaryPrimitives.WriteUInt16BigEndian(setEncodings.AsSpan(2, 2), 4);
        BinaryPrimitives.WriteInt32BigEndian(setEncodings.AsSpan(4, 4), 1);  // CopyRect
        BinaryPrimitives.WriteInt32BigEndian(setEncodings.AsSpan(8, 4), 16); // ZRLE
        BinaryPrimitives.WriteInt32BigEndian(setEncodings.AsSpan(12, 4), 6); // Zlib
        BinaryPrimitives.WriteInt32BigEndian(setEncodings.AsSpan(16, 4), 0); // Raw
        await WriteDirectAsync(stream, setEncodings, ct).ConfigureAwait(false);
    }

    private static async Task<bool> PerformVeNCryptAsync(
        Session s,
        string host,
        string? username,
        string? password,
        RemoteCertificateValidationCallback? tlsCertValidation,
        bool is38,
        CancellationToken ct)
    {
        Stream stream = s.Stream!;

        // 1. Version negotiation (client requests 0.2; status 0 = accepted)
        byte[] serverVer = await ReadExactAsync(stream, 2, ct).ConfigureAwait(false);
        await WriteDirectAsync(stream, new byte[] { 0, 2 }, ct).ConfigureAwait(false);
        byte versionStatus = (await ReadExactAsync(stream, 1, ct).ConfigureAwait(false))[0];
        if (versionStatus != 0)
            throw new NotSupportedException($"Unsupported VeNCrypt version {serverVer[0]}.{serverVer[1]}.");

        // 2. Read offered subtypes (uint32 big-endian)
        byte subCount = (await ReadExactAsync(stream, 1, ct).ConfigureAwait(false))[0];
        if (subCount == 0)
            throw new InvalidOperationException("VeNCrypt server offered no security subtypes.");

        byte[] subBytes = await ReadExactAsync(stream, subCount * 4, ct).ConfigureAwait(false);
        uint[] subtypes = new uint[subCount];
        for (int i = 0; i < subCount; i++)
            subtypes[i] = BinaryPrimitives.ReadUInt32BigEndian(subBytes.AsSpan(i * 4, 4));

        // 3. Pick best supported subtype (prefer X509 TLS over anonymous TLS over Plain)
        uint[] preference;
        if (!string.IsNullOrEmpty(password))
        {
            preference = !string.IsNullOrEmpty(username)
                ? new uint[] { 262, 261, 259, 258, 260, 257, 256 }
                : new uint[] { 261, 258, 260, 257, 262, 259, 256 };
        }
        else
        {
            preference = new uint[] { 260, 257, 261, 258, 262, 259, 256 };
        }

        uint chosenSubtype = 0;
        foreach (uint candidate in preference)
        {
            if (subtypes.Contains(candidate))
            {
                chosenSubtype = candidate;
                break;
            }
        }

        if (chosenSubtype == 0)
            throw new NotSupportedException($"Unsupported VeNCrypt subtypes: {string.Join(", ", subtypes)}");

        byte[] choiceBuf = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(choiceBuf, chosenSubtype);
        await WriteDirectAsync(stream, choiceBuf, ct).ConfigureAwait(false);

        // 4. Subtype ack: 1 = OK, 0 = rejected
        byte ack = (await ReadExactAsync(stream, 1, ct).ConfigureAwait(false))[0];
        if (ack == 0)
            throw new InvalidOperationException($"VeNCrypt server rejected subtype {chosenSubtype}.");

        // 5. Upgrade to TLS for subtypes 257..262
        if (chosenSubtype is >= 257 and <= 262)
        {
            var sslStream = new SslStream(
                s.Stream!,
                leaveInnerStreamOpen: false,
                tlsCertValidation ?? ((_, _, _, _) => true));
            await sslStream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, ct)
                .ConfigureAwait(false);
            s.Stream = sslStream;
            stream = sslStream;
        }

        // 6. Inner authentication
        if (chosenSubtype is 258 or 261) // TLSVnc / X509Vnc
        {
            if (string.IsNullOrEmpty(password))
                throw new UnauthorizedAccessException("This VNC server requires a password.");

            byte[] challenge = await ReadExactAsync(stream, 16, ct).ConfigureAwait(false);
            await WriteDirectAsync(stream, EncryptVncChallenge(challenge, password), ct).ConfigureAwait(false);
        }
        else if (chosenSubtype is 256 or 259 or 262) // Plain / TLSPlain / X509Plain
        {
            if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password))
                throw new UnauthorizedAccessException("This VNC server requires a username and password.");

            byte[] userBytes = Encoding.UTF8.GetBytes(username);
            byte[] passBytes = Encoding.UTF8.GetBytes(password);
            byte[] plainMsg = new byte[8 + userBytes.Length + passBytes.Length];
            BinaryPrimitives.WriteUInt32BigEndian(plainMsg.AsSpan(0, 4), (uint)userBytes.Length);
            BinaryPrimitives.WriteUInt32BigEndian(plainMsg.AsSpan(4, 4), (uint)passBytes.Length);
            userBytes.CopyTo(plainMsg, 8);
            passBytes.CopyTo(plainMsg, 8 + userBytes.Length);
            await WriteDirectAsync(stream, plainMsg, ct).ConfigureAwait(false);
        }

        return is38 || chosenSubtype is not (257 or 260);
    }

    // ------------------------------------------------------------------ outgoing messages

    public void SendPointerEvent(byte buttonMask, int x, int y)
    {
        var s = _session;
        if (s is not { Ready: true }) return;

        byte[] msg = new byte[6];
        msg[0] = 5; // PointerEvent
        msg[1] = buttonMask;
        BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(2, 2), (ushort)Math.Clamp(x, 0, Math.Max(0, s.Width - 1)));
        BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(4, 2), (ushort)Math.Clamp(y, 0, Math.Max(0, s.Height - 1)));
        Enqueue(s, msg);
    }

    public void SendKeyEvent(bool down, uint keysym)
    {
        var s = _session;
        if (s is not { Ready: true }) return;

        byte[] msg = new byte[8];
        msg[0] = 4; // KeyEvent
        msg[1] = down ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt32BigEndian(msg.AsSpan(4, 4), keysym);
        Enqueue(s, msg);
    }

    public void SendClipboardText(string text)
    {
        var s = _session;
        if (s is not { Ready: true } || string.IsNullOrEmpty(text)) return;

        // RFC 6143 §7.5.6: ISO 8859-1 (Latin-1) with LF line endings.
        string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        byte[] payload = Encoding.Latin1.GetBytes(normalized);
        if (payload.Length == 0 || payload.Length > MaxClipboardBytes) return;

        byte[] msg = new byte[8 + payload.Length];
        msg[0] = 6; // ClientCutText
        BinaryPrimitives.WriteUInt32BigEndian(msg.AsSpan(4, 4), (uint)payload.Length);
        payload.CopyTo(msg, 8);
        Enqueue(s, msg);
    }

    private static byte[] BuildUpdateRequest(bool incremental, int x, int y, int width, int height)
    {
        byte[] msg = new byte[10];
        msg[0] = 3; // FramebufferUpdateRequest
        msg[1] = incremental ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(2, 2), (ushort)x);
        BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(4, 2), (ushort)y);
        BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(6, 2), (ushort)width);
        BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(8, 2), (ushort)height);
        return msg;
    }

    private static void Enqueue(Session s, byte[] message) => s.Outbox.Writer.TryWrite(message);

    private async Task WriterLoopAsync(Session s)
    {
        try
        {
            await foreach (byte[] msg in s.Outbox.Reader.ReadAllAsync(s.Cts.Token).ConfigureAwait(false))
                await s.Stream!.WriteAsync(msg, s.Cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // session closed
        }
        catch (Exception ex)
        {
            Fail(s, ex.Message);
        }
    }

    // ------------------------------------------------------------------ incoming messages

    private async Task ReceiveLoopAsync(Session s)
    {
        string reason = "The connection was closed.";
        CancellationToken ct = s.Cts.Token;
        Stream stream = s.Stream!;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                byte msgType = (await ReadExactAsync(stream, 1, ct).ConfigureAwait(false))[0];
                switch (msgType)
                {
                    case 0: // FramebufferUpdate
                    {
                        byte[] hdr = await ReadExactAsync(stream, 3, ct).ConfigureAwait(false);
                        ushort numRects = BinaryPrimitives.ReadUInt16BigEndian(hdr.AsSpan(1, 2));
                        for (int i = 0; i < numRects; i++)
                        {
                            byte[] rectHdr = await ReadExactAsync(stream, 12, ct).ConfigureAwait(false);
                            int x = BinaryPrimitives.ReadUInt16BigEndian(rectHdr.AsSpan(0, 2));
                            int y = BinaryPrimitives.ReadUInt16BigEndian(rectHdr.AsSpan(2, 2));
                            int w = BinaryPrimitives.ReadUInt16BigEndian(rectHdr.AsSpan(4, 2));
                            int h = BinaryPrimitives.ReadUInt16BigEndian(rectHdr.AsSpan(6, 2));
                            int encoding = BinaryPrimitives.ReadInt32BigEndian(rectHdr.AsSpan(8, 4));

                            if (x + w > s.Width || y + h > s.Height)
                                throw new InvalidDataException("The server sent a rectangle outside the screen.");

                            if (encoding == 0) // Raw
                            {
                                int byteCount = checked(w * h * 4); // bounded by the validated screen size
                                byte[] pixels = byteCount > 0
                                    ? await ReadExactAsync(stream, byteCount, ct).ConfigureAwait(false)
                                    : Array.Empty<byte>();
                                FramebufferUpdated?.Invoke(x, y, w, h, pixels);
                            }
                            else if (encoding == 1) // CopyRect
                            {
                                byte[] src = await ReadExactAsync(stream, 4, ct).ConfigureAwait(false);
                                int srcX = BinaryPrimitives.ReadUInt16BigEndian(src.AsSpan(0, 2));
                                int srcY = BinaryPrimitives.ReadUInt16BigEndian(src.AsSpan(2, 2));
                                CopyRectReceived?.Invoke(srcX, srcY, x, y, w, h);
                            }
                            else if (encoding == 6) // Zlib
                            {
                                byte[] lenBuf = await ReadExactAsync(stream, 4, ct).ConfigureAwait(false);
                                uint compressedLen = BinaryPrimitives.ReadUInt32BigEndian(lenBuf);
                                if (compressedLen > VncEncodingDecoder.MaxCompressedRectBytes)
                                    throw new InvalidDataException($"Zlib rectangle length too large: {compressedLen}");

                                byte[] compressed = compressedLen > 0
                                    ? await ReadExactAsync(stream, (int)compressedLen, ct).ConfigureAwait(false)
                                    : Array.Empty<byte>();
                                s.ZlibInflater ??= new VncZlibInflater();
                                byte[] pixels = VncEncodingDecoder.DecodeZlib(s.ZlibInflater, compressed, w, h);
                                FramebufferUpdated?.Invoke(x, y, w, h, pixels);
                            }
                            else if (encoding == 16) // ZRLE
                            {
                                byte[] lenBuf = await ReadExactAsync(stream, 4, ct).ConfigureAwait(false);
                                uint compressedLen = BinaryPrimitives.ReadUInt32BigEndian(lenBuf);
                                if (compressedLen > VncEncodingDecoder.MaxCompressedRectBytes)
                                    throw new InvalidDataException($"ZRLE rectangle length too large: {compressedLen}");

                                byte[] compressed = compressedLen > 0
                                    ? await ReadExactAsync(stream, (int)compressedLen, ct).ConfigureAwait(false)
                                    : Array.Empty<byte>();
                                s.ZrleInflater ??= new VncZlibInflater();
                                byte[] pixels = VncEncodingDecoder.DecodeZrle(s.ZrleInflater, compressed, w, h);
                                FramebufferUpdated?.Invoke(x, y, w, h, pixels);
                            }
                            else
                            {
                                throw new NotSupportedException($"Unsupported VNC encoding: {encoding}");
                            }
                        }

                        Enqueue(s, BuildUpdateRequest(true, 0, 0, s.Width, s.Height));
                        break;
                    }
                    case 1: // SetColourMapEntries
                    {
                        byte[] hdr = await ReadExactAsync(stream, 5, ct).ConfigureAwait(false);
                        ushort count = BinaryPrimitives.ReadUInt16BigEndian(hdr.AsSpan(3, 2));
                        await SkipAsync(stream, count * 6L, ct).ConfigureAwait(false);
                        break;
                    }
                    case 2: // Bell
                        break;
                    case 3: // ServerCutText
                    {
                        byte[] hdr = await ReadExactAsync(stream, 7, ct).ConfigureAwait(false);
                        uint len = BinaryPrimitives.ReadUInt32BigEndian(hdr.AsSpan(3, 4));
                        if (len == 0) break;
                        if (len > MaxClipboardBytes)
                        {
                            await SkipAsync(stream, len, ct).ConfigureAwait(false);
                            break;
                        }

                        byte[] textBytes = await ReadExactAsync(stream, (int)len, ct).ConfigureAwait(false);
                        string text = Encoding.Latin1.GetString(textBytes);
                        ServerClipboardReceived?.Invoke(text);
                        break;
                    }
                    default:
                        throw new InvalidDataException($"Unknown VNC server message type: {msgType}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // closed locally
        }
        catch (Exception ex)
        {
            reason = ex.Message;
        }

        Fail(s, reason);
    }

    /// <summary>
    /// Ends a session because of an error / remote close. Only reports it if the session is still the
    /// current one and was not closed on purpose.
    /// </summary>
    private void Fail(Session s, string reason)
    {
        bool wasCurrent = Interlocked.CompareExchange(ref _session, null, s) == s;
        Teardown(s);
        if (wasCurrent && !s.Suppress)
            Disconnected?.Invoke(reason);
    }

    // ------------------------------------------------------------------ helpers

    private static async Task<string> ReadReasonStringAsync(Stream stream, CancellationToken ct)
    {
        uint len = BinaryPrimitives.ReadUInt32BigEndian(await ReadExactAsync(stream, 4, ct).ConfigureAwait(false));
        if (len == 0 || len > 4096) return "Unknown error";
        return Encoding.UTF8.GetString(await ReadExactAsync(stream, (int)len, ct).ConfigureAwait(false));
    }

    private static async Task<byte[]> ReadExactAsync(Stream stream, int count, CancellationToken ct)
    {
        byte[] buffer = new byte[count];
        int offset = 0;
        while (offset < count)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset, count - offset), ct).ConfigureAwait(false);
            if (read == 0) throw new EndOfStreamException("The remote VNC server closed the connection.");
            offset += read;
        }
        return buffer;
    }

    private static async Task SkipAsync(Stream stream, long count, CancellationToken ct)
    {
        byte[] scratch = new byte[8192];
        while (count > 0)
        {
            int chunk = (int)Math.Min(scratch.Length, count);
            int read = await stream.ReadAsync(scratch.AsMemory(0, chunk), ct).ConfigureAwait(false);
            if (read == 0) throw new EndOfStreamException("The remote VNC server closed the connection.");
            count -= read;
        }
    }

    private static async Task WriteDirectAsync(Stream stream, byte[] data, CancellationToken ct)
        => await stream.WriteAsync(data, ct).ConfigureAwait(false);

    private static byte[] EncryptVncChallenge(byte[] challenge, string password)
    {
        byte[] key = new byte[8];
        byte[] pwdBytes = Encoding.ASCII.GetBytes(password);
        Array.Copy(pwdBytes, key, Math.Min(8, pwdBytes.Length));

        // RFB requires reversing the bit order of each byte of the DES key.
        for (int i = 0; i < 8; i++)
            key[i] = ReverseBits(key[i]);

        try
        {
            using var des = DES.Create();
            des.Key = key;
            des.Mode = CipherMode.ECB;
            des.Padding = PaddingMode.None;

            using var encryptor = des.CreateEncryptor();
            byte[] output = new byte[16];
            encryptor.TransformBlock(challenge, 0, 8, output, 0);
            encryptor.TransformBlock(challenge, 8, 8, output, 8);
            return output;
        }
        catch (CryptographicException)
        {
            throw new InvalidOperationException(
                "This VNC password cannot be used: it produces a DES key that Windows rejects as weak. " +
                "Please choose a different VNC password on the server.");
        }
    }

    private static byte ReverseBits(byte b)
    {
        byte r = 0;
        for (int i = 0; i < 8; i++)
        {
            r = (byte)((r << 1) | (b & 1));
            b >>= 1;
        }
        return r;
    }

    private void Abort(Session s)
    {
        Interlocked.CompareExchange(ref _session, null, s);
        s.Suppress = true;
        Teardown(s);
    }

    private static void Teardown(Session s)
    {
        s.Ready = false;
        try { s.Outbox.Writer.TryComplete(); } catch { }
        try { s.Cts.Cancel(); } catch { }
        try { s.ZlibInflater?.Dispose(); } catch { }
        try { s.ZrleInflater?.Dispose(); } catch { }
        try { s.Stream?.Dispose(); } catch { }
        try { s.Tcp.Dispose(); } catch { }
    }

    /// <summary>Closes the current session on purpose (no Disconnected event is raised).</summary>
    public void Disconnect()
    {
        var s = Interlocked.Exchange(ref _session, null);
        if (s == null) return;
        s.Suppress = true;
        Teardown(s);
    }

    public void Dispose() => Disconnect();
}
