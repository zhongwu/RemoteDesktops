using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using RemoteDesktops.Services;

namespace RemoteDesktops.Tests;

/// <summary>Runs the VNC client against a minimal scripted RFB 3.8 server on localhost.</summary>
public class VncClientTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Connects_without_a_password_and_receives_a_raw_update()
    {
        using var server = new FakeVncServer(width: 4, height: 2, name: "test desk");
        var serverDone = server.RunAsync(async stream =>
        {
            await FakeVncServer.ReadExactAsync(stream, 10); // initial full FramebufferUpdateRequest

            byte[] pixels = { 1, 2, 3, 0, 4, 5, 6, 0 };
            await stream.WriteAsync(FakeVncServer.RawUpdate(x: 1, y: 1, w: 2, h: 1, pixels));

            await FakeVncServer.ReadExactAsync(stream, 10); // incremental request after the update
        });

        using var client = new VncClient();
        var connected = new TaskCompletionSource<(int, int, string)>();
        var updated = new TaskCompletionSource<(int, int, int, int, byte[])>();
        client.Connected += (w, h, n) => connected.TrySetResult((w, h, n));
        client.FramebufferUpdated += (x, y, w, h, p) => updated.TrySetResult((x, y, w, h, p));

        await client.ConnectAsync("127.0.0.1", server.Port, password: null);

        Assert.Equal((4, 2, "test desk"), await connected.Task.WaitAsync(Timeout));
        var (ux, uy, uw, uh, data) = await updated.Task.WaitAsync(Timeout);
        Assert.Equal((1, 1, 2, 1), (ux, uy, uw, uh));
        Assert.Equal(new byte[] { 1, 2, 3, 0, 4, 5, 6, 0 }, data);
        await serverDone.WaitAsync(Timeout);
    }

    [Fact]
    public async Task A_rectangle_outside_the_screen_disconnects_with_a_reason()
    {
        using var server = new FakeVncServer(width: 4, height: 2, name: "x");
        var serverDone = server.RunAsync(async stream =>
        {
            await FakeVncServer.ReadExactAsync(stream, 10);
            await stream.WriteAsync(FakeVncServer.RawUpdate(x: 3, y: 0, w: 5, h: 1, new byte[20]));
        });

        using var client = new VncClient();
        var disconnected = new TaskCompletionSource<string>();
        client.Disconnected += reason => disconnected.TrySetResult(reason);

        await client.ConnectAsync("127.0.0.1", server.Port, password: null);

        Assert.Contains("outside the screen", await disconnected.Task.WaitAsync(Timeout));
        Assert.False(client.IsConnected);
        await serverDone.WaitAsync(Timeout);
    }

    [Fact]
    public async Task A_server_that_requires_a_password_is_refused_without_one()
    {
        using var server = new FakeVncServer(width: 4, height: 2, name: "x", securityTypes: new byte[] { 2 });
        _ = server.RunAsync(_ => Task.CompletedTask, completeHandshake: false);

        using var client = new VncClient();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => client.ConnectAsync("127.0.0.1", server.Port, password: null).WaitAsync(Timeout));
    }

    private sealed class FakeVncServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly int _width, _height;
        private readonly string _name;
        private readonly byte[] _securityTypes;

        public FakeVncServer(int width, int height, string name, byte[]? securityTypes = null)
        {
            _width = width;
            _height = height;
            _name = name;
            _securityTypes = securityTypes ?? new byte[] { 1 }; // None
            _listener.Start();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public async Task RunAsync(Func<NetworkStream, Task> afterHandshake, bool completeHandshake = true)
        {
            using var tcp = await _listener.AcceptTcpClientAsync();
            var stream = tcp.GetStream();

            await stream.WriteAsync(Encoding.ASCII.GetBytes("RFB 003.008\n"));
            await ReadExactAsync(stream, 12);
            await stream.WriteAsync(new[] { (byte)_securityTypes.Length }.Concat(_securityTypes).ToArray());
            if (!completeHandshake)
            {
                await Task.Delay(500); // give the client time to reject the offer
                return;
            }

            await ReadExactAsync(stream, 1);         // chosen security type
            await stream.WriteAsync(new byte[4]);    // SecurityResult: OK
            await ReadExactAsync(stream, 1);         // ClientInit

            byte[] name = Encoding.UTF8.GetBytes(_name);
            byte[] init = new byte[24 + name.Length];
            BinaryPrimitives.WriteUInt16BigEndian(init.AsSpan(0, 2), (ushort)_width);
            BinaryPrimitives.WriteUInt16BigEndian(init.AsSpan(2, 2), (ushort)_height);
            BinaryPrimitives.WriteUInt32BigEndian(init.AsSpan(20, 4), (uint)name.Length);
            name.CopyTo(init, 24);
            await stream.WriteAsync(init);

            await ReadExactAsync(stream, 20);        // SetPixelFormat
            await ReadExactAsync(stream, 12);        // SetEncodings (2 encodings)

            await afterHandshake(stream);
        }

        public static byte[] RawUpdate(int x, int y, int w, int h, byte[] pixels)
        {
            byte[] msg = new byte[4 + 12 + pixels.Length];
            BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(2, 2), 1); // one rectangle
            BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(4, 2), (ushort)x);
            BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(6, 2), (ushort)y);
            BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(8, 2), (ushort)w);
            BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(10, 2), (ushort)h);
            // encoding 0 = Raw (bytes 12..15 already zero)
            pixels.CopyTo(msg, 16);
            return msg;
        }

        public static async Task ReadExactAsync(Stream stream, int count)
        {
            byte[] buffer = new byte[count];
            int offset = 0;
            while (offset < count)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(offset));
                if (read == 0) throw new EndOfStreamException();
                offset += read;
            }
        }

        public void Dispose() => _listener.Stop();
    }
}
