using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using RemoteDesktops.Services;

namespace RemoteDesktops.Tests;

public class VncEncodingAndTlsTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Decodes_persistent_zlib_stream_across_multiple_rectangles()
    {
        byte[] rect1Pixels =
        {
            10, 20, 30, 0,  40, 50, 60, 0,
            70, 80, 90, 0,  100, 110, 120, 0
        };
        byte[] rect2Pixels =
        {
            10, 20, 30, 0,  40, 50, 60, 0,
            11, 22, 33, 0,  44, 55, 66, 0
        };

        using var server = new TestServer(width: 4, height: 4, name: "zlib");
        var serverDone = server.RunBasicAsync(async stream =>
        {
            await ReadExactAsync(stream, 10); // initial full request

            using var buffer = new MemoryStream();
            using var z = new ZLibStream(buffer, CompressionLevel.Fastest, leaveOpen: true);

            byte[] chunk1 = CompressChunk(z, buffer, rect1Pixels);
            await stream.WriteAsync(BuildCompressedRectUpdate(encoding: 6, x: 0, y: 0, w: 2, h: 2, chunk1));
            await ReadExactAsync(stream, 10); // incremental request

            byte[] chunk2 = CompressChunk(z, buffer, rect2Pixels);
            await stream.WriteAsync(BuildCompressedRectUpdate(encoding: 6, x: 2, y: 2, w: 2, h: 2, chunk2));
            await ReadExactAsync(stream, 10); // incremental request
        });

        using var client = new VncClient();
        var updates = new List<(int x, int y, int w, int h, byte[] pixels)>();
        var twoReceived = new TaskCompletionSource<bool>();
        client.FramebufferUpdated += (x, y, w, h, p) =>
        {
            lock (updates)
            {
                updates.Add((x, y, w, h, p));
                if (updates.Count == 2)
                    twoReceived.TrySetResult(true);
            }
        };

        await client.ConnectAsync("127.0.0.1", server.Port, password: null);
        await twoReceived.Task.WaitAsync(Timeout);
        await serverDone.WaitAsync(Timeout);

        Assert.Equal((0, 0, 2, 2), (updates[0].x, updates[0].y, updates[0].w, updates[0].h));
        Assert.Equal(rect1Pixels, updates[0].pixels);
        Assert.Equal((2, 2, 2, 2), (updates[1].x, updates[1].y, updates[1].w, updates[1].h));
        Assert.Equal(rect2Pixels, updates[1].pixels);
    }

    [Fact]
    public async Task Decodes_zrle_all_subencodings_and_multiple_tiles_across_rectangles()
    {
        // Build a 70x4 rectangle -> two horizontal tiles: 64x4 (256 px) and 6x4 (24 px).
        // Rectangle 1:
        //   Tile 0 (64x4): subencoding 128 (Plain RLE)
        //   Tile 1 (6x4):  subencoding 1 (Solid)
        // Rectangle 2 (reuses same persistent zlib stream):
        //   4x2 packed palette 1-bit (subencoding 2)
        // Rectangle 3 (same stream):
        //   4x2 packed palette 2-bit (subencoding 4)
        // Rectangle 4 (same stream):
        //   4x2 packed palette 4-bit (subencoding 8)
        // Rectangle 5 (same stream):
        //   4x2 palette RLE (subencoding 130 = 2 colors)
        // Rectangle 6 (same stream):
        //   2x2 raw (subencoding 0)

        var expectedR1 = new byte[70 * 4 * 4];
        byte[] r1Payload;
        using (var ms = new MemoryStream())
        {
            // Tile 0 (64x4 = 256 px): Plain RLE — 255 px of (1,2,3) + 1 px of (4,5,6)
            ms.WriteByte(128);
            ms.Write(new byte[] { 1, 2, 3 });
            ms.WriteByte(254); // 1 + 254 = 255
            ms.Write(new byte[] { 4, 5, 6 });
            ms.WriteByte(0);   // 1 + 0 = 1

            for (int i = 0; i < 255; i++)
                SetPixel(expectedR1, 70, i % 64, i / 64, 1, 2, 3);
            SetPixel(expectedR1, 70, 63, 3, 4, 5, 6);

            // Tile 1 (6x4): Solid (9, 8, 7)
            ms.WriteByte(1);
            ms.Write(new byte[] { 9, 8, 7 });
            for (int py = 0; py < 4; py++)
                for (int px = 64; px < 70; px++)
                    SetPixel(expectedR1, 70, px, py, 9, 8, 7);

            r1Payload = ms.ToArray();
        }

        // 1-bit packed palette (4x2): palette [0=(10,0,0), 1=(0,20,0)]
        byte[] r2Payload =
        {
            2,
            10, 0, 0, 0, 20, 0,
            0b1010_0000, // row 0: 1, 0, 1, 0
            0b0101_0000  // row 1: 0, 1, 0, 1
        };
        var expectedR2 = new byte[4 * 2 * 4];
        int[,] r2Idx = { { 1, 0, 1, 0 }, { 0, 1, 0, 1 } };
        for (int y = 0; y < 2; y++)
            for (int x = 0; x < 4; x++)
                SetPixel(expectedR2, 4, x, y, r2Idx[y, x] == 0 ? (byte)10 : (byte)0, r2Idx[y, x] == 1 ? (byte)20 : (byte)0, 0);

        // 2-bit packed palette (4x2): 4 colors
        byte[] p2 = { 1, 0, 0, 2, 0, 0, 3, 0, 0, 4, 0, 0 };
        byte[] r3Payload =
        {
            4,
            1, 0, 0, 2, 0, 0, 3, 0, 0, 4, 0, 0,
            0b00_01_10_11, // row 0: 0,1,2,3
            0b11_10_01_00  // row 1: 3,2,1,0
        };
        var expectedR3 = new byte[4 * 2 * 4];
        int[,] r3Idx = { { 0, 1, 2, 3 }, { 3, 2, 1, 0 } };
        for (int y = 0; y < 2; y++)
            for (int x = 0; x < 4; x++)
            {
                int o = r3Idx[y, x] * 3;
                SetPixel(expectedR3, 4, x, y, p2[o], p2[o + 1], p2[o + 2]);
            }

        // 4-bit packed palette (4x2): palette size 8
        byte[] r4Payload = new byte[1 + 8 * 3 + 4];
        r4Payload[0] = 8;
        for (int i = 0; i < 8; i++)
        {
            r4Payload[1 + i * 3] = (byte)(i * 10);
            r4Payload[1 + i * 3 + 1] = (byte)(i * 5);
            r4Payload[1 + i * 3 + 2] = (byte)i;
        }
        r4Payload[1 + 24] = 0x01; // row 0: 0,1
        r4Payload[1 + 25] = 0x23; // row 0: 2,3
        r4Payload[1 + 26] = 0x45; // row 1: 4,5
        r4Payload[1 + 27] = 0x67; // row 1: 6,7
        var expectedR4 = new byte[4 * 2 * 4];
        for (int i = 0; i < 8; i++)
            SetPixel(expectedR4, 4, i % 4, i / 4, (byte)(i * 10), (byte)(i * 5), (byte)i);

        // Palette RLE (4x2): subencoding 130 (palette size 2: 0=(100,101,102), 1=(200,201,202))
        byte[] r5Payload =
        {
            130,
            100, 101, 102, 200, 201, 202,
            0x80, 2, // index 0, run 1+2 = 3
            0x01,    // index 1, run 1
            0x81, 3  // index 1, run 1+3 = 4
        };
        var expectedR5 = new byte[4 * 2 * 4];
        for (int i = 0; i < 3; i++) SetPixel(expectedR5, 4, i, 0, 100, 101, 102);
        SetPixel(expectedR5, 4, 3, 0, 200, 201, 202);
        for (int i = 0; i < 4; i++) SetPixel(expectedR5, 4, i, 1, 200, 201, 202);

        // Raw (2x2): subencoding 0
        byte[] r6Payload =
        {
            0,
            1, 2, 3, 4, 5, 6,
            7, 8, 9, 10, 11, 12
        };
        var expectedR6 = new byte[2 * 2 * 4];
        SetPixel(expectedR6, 2, 0, 0, 1, 2, 3);
        SetPixel(expectedR6, 2, 1, 0, 4, 5, 6);
        SetPixel(expectedR6, 2, 0, 1, 7, 8, 9);
        SetPixel(expectedR6, 2, 1, 1, 10, 11, 12);

        var items = new (int w, int h, byte[] payload, byte[] expected)[]
        {
            (70, 4, r1Payload, expectedR1),
            (4, 2, r2Payload, expectedR2),
            (4, 2, r3Payload, expectedR3),
            (4, 2, r4Payload, expectedR4),
            (4, 2, r5Payload, expectedR5),
            (2, 2, r6Payload, expectedR6),
        };

        using var server = new TestServer(width: 70, height: 4, name: "zrle");
        var serverDone = server.RunBasicAsync(async stream =>
        {
            using var buffer = new MemoryStream();
            using var z = new ZLibStream(buffer, CompressionLevel.Fastest, leaveOpen: true);

            foreach (var item in items)
            {
                await ReadExactAsync(stream, 10);
                byte[] chunk = CompressChunk(z, buffer, item.payload);
                await stream.WriteAsync(BuildCompressedRectUpdate(encoding: 16, x: 0, y: 0, w: item.w, h: item.h, chunk));
            }
        });

        using var client = new VncClient();
        var received = new List<byte[]>();
        var done = new TaskCompletionSource<bool>();
        client.FramebufferUpdated += (_, _, _, _, p) =>
        {
            lock (received)
            {
                received.Add(p);
                if (received.Count == items.Length)
                    done.TrySetResult(true);
            }
        };

        await client.ConnectAsync("127.0.0.1", server.Port, password: null);
        await done.Task.WaitAsync(Timeout);
        await serverDone.WaitAsync(Timeout);

        for (int i = 0; i < items.Length; i++)
            Assert.Equal(items[i].expected, received[i]);
    }

    [Fact]
    public async Task Connects_with_vencrypt_x509_vnc_auth_over_tls()
    {
        using var cert = CreateSelfSignedCertificate();
        byte[] challenge = Enumerable.Range(0, 16).Select(i => (byte)(i + 1)).ToArray();
        byte[] expectedPixels = { 7, 8, 9, 0 };

        using var server = new TestServer(width: 1, height: 1, name: "tls-vnc");
        var serverDone = server.RunVeNCryptAsync(
            cert,
            offeredSubtypes: new uint[] { 261 }, // X509Vnc
            authenticateAsync: async stream =>
            {
                await stream.WriteAsync(challenge);
                byte[] response = await ReadExactAsync(stream, 16);
                Assert.Equal(EncryptVncChallenge(challenge, "secret"), response);
            },
            afterHandshake: async stream =>
            {
                await ReadExactAsync(stream, 10);
                await stream.WriteAsync(BuildRawUpdate(0, 0, 1, 1, expectedPixels));
            });

        using var client = new VncClient();
        var updated = new TaskCompletionSource<byte[]>();
        client.FramebufferUpdated += (_, _, _, _, p) => updated.TrySetResult(p);

        await client.ConnectAsync(
            "127.0.0.1",
            server.Port,
            password: "secret",
            tlsCertValidation: (_, _, _, _) => true);

        Assert.Equal(expectedPixels, await updated.Task.WaitAsync(Timeout));
        await serverDone.WaitAsync(Timeout);
    }

    [Fact]
    public async Task Connects_with_vencrypt_x509_plain_auth_over_tls()
    {
        string? receivedUser = null;
        string? receivedPass = null;
        byte[] expectedPixels = { 42, 43, 44, 0 };

        using var cert = CreateSelfSignedCertificate();
        using var server = new TestServer(width: 1, height: 1, name: "tls-plain");
        var serverDone = server.RunVeNCryptAsync(
            cert,
            offeredSubtypes: new uint[] { 262 }, // X509Plain
            authenticateAsync: async stream =>
            {
                byte[] lens = await ReadExactAsync(stream, 8);
                uint ulen = BinaryPrimitives.ReadUInt32BigEndian(lens.AsSpan(0, 4));
                uint plen = BinaryPrimitives.ReadUInt32BigEndian(lens.AsSpan(4, 4));
                receivedUser = Encoding.UTF8.GetString(await ReadExactAsync(stream, (int)ulen));
                receivedPass = Encoding.UTF8.GetString(await ReadExactAsync(stream, (int)plen));
            },
            afterHandshake: async stream =>
            {
                await ReadExactAsync(stream, 10);
                await stream.WriteAsync(BuildRawUpdate(0, 0, 1, 1, expectedPixels));
            });

        using var client = new VncClient();
        var updated = new TaskCompletionSource<byte[]>();
        client.FramebufferUpdated += (_, _, _, _, p) => updated.TrySetResult(p);

        await client.ConnectAsync(
            "127.0.0.1",
            server.Port,
            password: "p@ss",
            username: "alice",
            tlsCertValidation: (_, _, _, _) => true);

        Assert.Equal(expectedPixels, await updated.Task.WaitAsync(Timeout));
        await serverDone.WaitAsync(Timeout);
        Assert.Equal("alice", receivedUser);
        Assert.Equal("p@ss", receivedPass);
    }

    [Fact]
    public async Task VeNCrypt_plain_without_credentials_throws_unauthorized()
    {
        using var cert = CreateSelfSignedCertificate();
        using var server = new TestServer(width: 1, height: 1, name: "tls-plain");
        _ = server.RunVeNCryptAsync(
            cert,
            offeredSubtypes: new uint[] { 262 }, // X509Plain
            authenticateAsync: async _ => await Task.Delay(500),
            afterHandshake: _ => Task.CompletedTask);

        using var client = new VncClient();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            client.ConnectAsync(
                "127.0.0.1",
                server.Port,
                password: null,
                username: null,
                tlsCertValidation: (_, _, _, _) => true).WaitAsync(Timeout));
    }

    // ------------------------------------------------------------------ helpers

    private static byte[] CompressChunk(ZLibStream z, MemoryStream buffer, byte[] data)
    {
        buffer.SetLength(0);
        z.Write(data);
        z.Flush();
        return buffer.ToArray();
    }

    private static void SetPixel(byte[] buf, int stridePixels, int x, int y, byte b, byte g, byte r)
    {
        int i = (y * stridePixels + x) * 4;
        buf[i] = b;
        buf[i + 1] = g;
        buf[i + 2] = r;
        buf[i + 3] = 0;
    }

    private static byte[] BuildCompressedRectUpdate(int encoding, int x, int y, int w, int h, byte[] compressed)
    {
        byte[] msg = new byte[4 + 12 + 4 + compressed.Length];
        BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(2, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(4, 2), (ushort)x);
        BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(6, 2), (ushort)y);
        BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(8, 2), (ushort)w);
        BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(10, 2), (ushort)h);
        BinaryPrimitives.WriteInt32BigEndian(msg.AsSpan(12, 4), encoding);
        BinaryPrimitives.WriteUInt32BigEndian(msg.AsSpan(16, 4), (uint)compressed.Length);
        compressed.CopyTo(msg, 20);
        return msg;
    }

    private static byte[] BuildRawUpdate(int x, int y, int w, int h, byte[] pixels)
    {
        byte[] msg = new byte[4 + 12 + pixels.Length];
        BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(2, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(4, 2), (ushort)x);
        BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(6, 2), (ushort)y);
        BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(8, 2), (ushort)w);
        BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(10, 2), (ushort)h);
        pixels.CopyTo(msg, 16);
        return msg;
    }

    private static X509Certificate2 CreateSelfSignedCertificate()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=127.0.0.1", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var ephemeral = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        byte[] pfx = ephemeral.Export(X509ContentType.Pfx);
        return X509CertificateLoader.LoadPkcs12(pfx, password: null);
    }

    private static byte[] EncryptVncChallenge(byte[] challenge, string password)
    {
        byte[] key = new byte[8];
        byte[] pwdBytes = Encoding.ASCII.GetBytes(password);
        Array.Copy(pwdBytes, key, Math.Min(8, pwdBytes.Length));
        for (int i = 0; i < 8; i++)
        {
            byte b = key[i], r = 0;
            for (int j = 0; j < 8; j++) { r = (byte)((r << 1) | (b & 1)); b >>= 1; }
            key[i] = r;
        }

        using var des = DES.Create();
        des.Key = key;
        des.Mode = CipherMode.ECB;
        des.Padding = PaddingMode.None;
        using var enc = des.CreateEncryptor();
        byte[] output = new byte[16];
        enc.TransformBlock(challenge, 0, 8, output, 0);
        enc.TransformBlock(challenge, 8, 8, output, 8);
        return output;
    }

    private static async Task<byte[]> ReadExactAsync(Stream stream, int count)
    {
        byte[] buffer = new byte[count];
        int offset = 0;
        while (offset < count)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset));
            if (read == 0) throw new EndOfStreamException();
            offset += read;
        }
        return buffer;
    }

    private sealed class TestServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly int _width, _height;
        private readonly string _name;

        public TestServer(int width, int height, string name)
        {
            _width = width;
            _height = height;
            _name = name;
            _listener.Start();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public async Task RunBasicAsync(Func<Stream, Task> afterHandshake)
        {
            using var tcp = await _listener.AcceptTcpClientAsync();
            Stream stream = tcp.GetStream();

            await stream.WriteAsync(Encoding.ASCII.GetBytes("RFB 003.008\n"));
            await ReadExactAsync(stream, 12);
            await stream.WriteAsync(new byte[] { 1, 1 }); // None
            await ReadExactAsync(stream, 1);              // chosen security
            await FinishHandshakeAsync(stream, afterHandshake);
        }

        public async Task RunVeNCryptAsync(
            X509Certificate2 cert,
            uint[] offeredSubtypes,
            Func<Stream, Task> authenticateAsync,
            Func<Stream, Task> afterHandshake)
        {
            using var tcp = await _listener.AcceptTcpClientAsync();
            Stream stream = tcp.GetStream();

            await stream.WriteAsync(Encoding.ASCII.GetBytes("RFB 003.008\n"));
            await ReadExactAsync(stream, 12);
            await stream.WriteAsync(new byte[] { 1, 19 }); // VeNCrypt
            Assert.Equal((byte)19, (await ReadExactAsync(stream, 1))[0]);

            await stream.WriteAsync(new byte[] { 0, 2 });  // server version 0.2
            Assert.Equal(new byte[] { 0, 2 }, await ReadExactAsync(stream, 2));
            await stream.WriteAsync(new byte[] { 0 });     // version status: 0 = OK

            byte[] subMsg = new byte[1 + offeredSubtypes.Length * 4];
            subMsg[0] = (byte)offeredSubtypes.Length;
            for (int i = 0; i < offeredSubtypes.Length; i++)
                BinaryPrimitives.WriteUInt32BigEndian(subMsg.AsSpan(1 + i * 4, 4), offeredSubtypes[i]);
            await stream.WriteAsync(subMsg);

            uint chosen = BinaryPrimitives.ReadUInt32BigEndian(await ReadExactAsync(stream, 4));
            await stream.WriteAsync(new byte[] { 1 });     // subtype ack: 1 = OK

            if (chosen is >= 257 and <= 262)
            {
                var ssl = new SslStream(stream, leaveInnerStreamOpen: false);
                await ssl.AuthenticateAsServerAsync(cert);
                stream = ssl;
            }

            try
            {
                await authenticateAsync(stream);
                await FinishHandshakeAsync(stream, afterHandshake);
            }
            catch (EndOfStreamException)
            {
                // Client rejected before completing auth (expected in negative test).
            }
            catch (IOException)
            {
                // Client closed stream on rejected auth (expected in negative test).
            }
        }

        private async Task FinishHandshakeAsync(Stream stream, Func<Stream, Task> afterHandshake)
        {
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
            byte[] encHdr = await ReadExactAsync(stream, 4);
            ushort encCount = BinaryPrimitives.ReadUInt16BigEndian(encHdr.AsSpan(2, 2));
            await ReadExactAsync(stream, encCount * 4);

            await afterHandshake(stream);
        }

        public void Dispose() => _listener.Stop();
    }
}
