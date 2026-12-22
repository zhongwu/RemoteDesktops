using System.IO;
using System.IO.Compression;

namespace RemoteDesktops.Services;

/// <summary>
/// Persistent zlib decompressor fed incrementally with compressed VNC rectangle payloads.
/// RFC 6143 requires keeping one zlib stream open across consecutive Zlib / ZRLE rectangles.
/// </summary>
internal sealed class VncZlibInflater : IDisposable
{
    private readonly ChunkedBufferStream _input = new();
    private readonly ZLibStream _zlib;

    public VncZlibInflater()
    {
        _zlib = new ZLibStream(_input, CompressionMode.Decompress, leaveOpen: true);
    }

    public void AppendCompressed(byte[] chunk) => _input.Append(chunk);

    public void ReadExact(Span<byte> destination)
    {
        int offset = 0;
        while (offset < destination.Length)
        {
            int read = _zlib.Read(destination[offset..]);
            if (read == 0)
                throw new InvalidDataException("Unexpected end of compressed VNC data stream.");
            offset += read;
        }
    }

    public byte ReadByteExact()
    {
        Span<byte> single = stackalloc byte[1];
        ReadExact(single);
        return single[0];
    }

    public void Dispose()
    {
        _zlib.Dispose();
        _input.Dispose();
    }

    private sealed class ChunkedBufferStream : Stream
    {
        private readonly Queue<byte[]> _chunks = new();
        private int _offset;

        public void Append(byte[] chunk)
        {
            if (chunk.Length > 0)
                _chunks.Enqueue(chunk);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int totalRead = 0;
            while (totalRead < count && _chunks.Count > 0)
            {
                byte[] front = _chunks.Peek();
                int available = front.Length - _offset;
                int toCopy = Math.Min(available, count - totalRead);

                Buffer.BlockCopy(front, _offset, buffer, offset + totalRead, toCopy);
                _offset += toCopy;
                totalRead += toCopy;

                if (_offset >= front.Length)
                {
                    _chunks.Dequeue();
                    _offset = 0;
                }
            }

            return totalRead;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>
/// Decoders for VNC Zlib (encoding 6) and ZRLE (encoding 16) rectangles targeting 32-bit BGRA output.
/// </summary>
internal static class VncEncodingDecoder
{
    public const int MaxCompressedRectBytes = 64 * 1024 * 1024; // 64 MB
    private const int TileSize = 64;

    public static byte[] DecodeZlib(VncZlibInflater inflater, byte[] compressed, int width, int height)
    {
        inflater.AppendCompressed(compressed);
        byte[] output = new byte[checked(width * height * 4)];
        if (output.Length > 0)
            inflater.ReadExact(output);
        return output;
    }

    /// <summary>
    /// Decodes a ZRLE rectangle (RFC 6143 §7.7.6) for 32bpp/depth-24 little-endian BGRX pixel format,
    /// where each CPIXEL is 3 bytes [B, G, R] expanded to 4-byte [B, G, R, 0].
    /// </summary>
    public static byte[] DecodeZrle(VncZlibInflater inflater, byte[] compressed, int width, int height)
    {
        inflater.AppendCompressed(compressed);
        byte[] output = new byte[checked(width * height * 4)];
        int stride = width * 4;

        Span<byte> cpixel = stackalloc byte[3];
        byte[] palette = new byte[128 * 3];
        byte[] rawTile = new byte[TileSize * TileSize * 3];
        byte[] rowBuf = new byte[(TileSize * 4 + 7) / 8];

        for (int ty = 0; ty < height; ty += TileSize)
        {
            int th = Math.Min(TileSize, height - ty);
            for (int tx = 0; tx < width; tx += TileSize)
            {
                int tw = Math.Min(TileSize, width - tx);
                int tilePixels = tw * th;
                byte subencoding = inflater.ReadByteExact();

                if (subencoding == 0)
                {
                    // Raw tile (3 bytes per CPIXEL)
                    int rawBytes = tilePixels * 3;
                    inflater.ReadExact(rawTile.AsSpan(0, rawBytes));
                    int src = 0;
                    for (int py = 0; py < th; py++)
                    {
                        int dst = (ty + py) * stride + tx * 4;
                        for (int px = 0; px < tw; px++)
                        {
                            output[dst] = rawTile[src];
                            output[dst + 1] = rawTile[src + 1];
                            output[dst + 2] = rawTile[src + 2];
                            output[dst + 3] = 0;
                            src += 3;
                            dst += 4;
                        }
                    }
                }
                else if (subencoding == 1)
                {
                    // Solid tile
                    inflater.ReadExact(cpixel);
                    byte b = cpixel[0], g = cpixel[1], r = cpixel[2];
                    for (int py = 0; py < th; py++)
                    {
                        int dst = (ty + py) * stride + tx * 4;
                        for (int px = 0; px < tw; px++)
                        {
                            output[dst] = b;
                            output[dst + 1] = g;
                            output[dst + 2] = r;
                            output[dst + 3] = 0;
                            dst += 4;
                        }
                    }
                }
                else if (subencoding is >= 2 and <= 16)
                {
                    // Packed palette tile
                    int paletteSize = subencoding;
                    inflater.ReadExact(palette.AsSpan(0, paletteSize * 3));
                    int bpp = paletteSize == 2 ? 1 : (paletteSize <= 4 ? 2 : 4);
                    int rowBytes = (tw * bpp + 7) / 8;

                    for (int py = 0; py < th; py++)
                    {
                        inflater.ReadExact(rowBuf.AsSpan(0, rowBytes));
                        int dst = (ty + py) * stride + tx * 4;
                        for (int px = 0; px < tw; px++)
                        {
                            int idx = bpp switch
                            {
                                1 => (rowBuf[px >> 3] >> (7 - (px & 7))) & 1,
                                2 => (rowBuf[px >> 2] >> (6 - 2 * (px & 3))) & 3,
                                _ => (rowBuf[px >> 1] >> (4 - 4 * (px & 1))) & 15
                            };
                            if (idx >= paletteSize)
                                throw new InvalidDataException($"ZRLE palette index {idx} out of range (size {paletteSize}).");

                            int pOff = idx * 3;
                            output[dst] = palette[pOff];
                            output[dst + 1] = palette[pOff + 1];
                            output[dst + 2] = palette[pOff + 2];
                            output[dst + 3] = 0;
                            dst += 4;
                        }
                    }
                }
                else if (subencoding == 128)
                {
                    // Plain RLE tile
                    int written = 0;
                    while (written < tilePixels)
                    {
                        inflater.ReadExact(cpixel);
                        int run = ReadRunLength(inflater);
                        if (written + run > tilePixels)
                            throw new InvalidDataException("ZRLE plain RLE run exceeded tile bounds.");

                        WriteRun(output, stride, tx, ty, tw, written, run, cpixel[0], cpixel[1], cpixel[2]);
                        written += run;
                    }
                }
                else if (subencoding is >= 130 and <= 255)
                {
                    // Palette RLE tile
                    int paletteSize = subencoding - 128;
                    inflater.ReadExact(palette.AsSpan(0, paletteSize * 3));

                    int written = 0;
                    while (written < tilePixels)
                    {
                        byte token = inflater.ReadByteExact();
                        int idx;
                        int run;
                        if ((token & 0x80) == 0)
                        {
                            idx = token;
                            run = 1;
                        }
                        else
                        {
                            idx = token & 0x7F;
                            run = ReadRunLength(inflater);
                        }

                        if (idx >= paletteSize)
                            throw new InvalidDataException($"ZRLE palette RLE index {idx} out of range (size {paletteSize}).");
                        if (written + run > tilePixels)
                            throw new InvalidDataException("ZRLE palette RLE run exceeded tile bounds.");

                        int pOff = idx * 3;
                        WriteRun(output, stride, tx, ty, tw, written, run, palette[pOff], palette[pOff + 1], palette[pOff + 2]);
                        written += run;
                    }
                }
                else
                {
                    throw new InvalidDataException($"Unsupported ZRLE subencoding: {subencoding}");
                }
            }
        }

        return output;
    }

    private static int ReadRunLength(VncZlibInflater inflater)
    {
        int run = 1;
        byte b;
        do
        {
            b = inflater.ReadByteExact();
            run += b;
        } while (b == 255);
        return run;
    }

    private static void WriteRun(
        byte[] output, int stride, int tx, int ty, int tw,
        int startPixel, int count, byte b, byte g, byte r)
    {
        int py = startPixel / tw;
        int px = startPixel % tw;
        for (int i = 0; i < count; i++)
        {
            int dst = (ty + py) * stride + (tx + px) * 4;
            output[dst] = b;
            output[dst + 1] = g;
            output[dst + 2] = r;
            output[dst + 3] = 0;

            px++;
            if (px == tw)
            {
                px = 0;
                py++;
            }
        }
    }
}
