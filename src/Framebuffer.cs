using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;

namespace MacVNC
{
    internal sealed class Wire
    {
        readonly Stream stream;
        readonly NetworkStream network;
        readonly Socket socket;
        readonly byte[] buffer;
        int pos, end;
        public long BytesRead { get; private set; }
        public bool HasBufferedData { get { return pos < end; } }
        public bool HasDataAvailable
        {
            get
            {
                if (pos < end) return true;
                if (network == null) return false;
                try { return network.DataAvailable; }
                catch { return false; }
            }
        }
        public Wire(Stream stream, int bufferSize = 0, Socket socket = null)
        {
            this.stream = stream;
            network = stream as NetworkStream;
            this.socket = socket;
            if (bufferSize > 0) buffer = new byte[bufferSize];
        }

        public bool WaitForDataUntil(long deadline, Func<bool> stop)
        {
            if (HasDataAvailable) return true;
            if (socket == null || deadline <= 0) return false;
            while (!stop())
            {
                long left = deadline - Stopwatch.GetTimestamp();
                if (left <= 0) return HasDataAvailable;
                int sliceUs = (int)Math.Min(4000L, Math.Max(1L, left * 1000000L / Stopwatch.Frequency));
                try
                {
                    if (socket.Poll(sliceUs, SelectMode.SelectRead))
                        return socket.Available > 0;
                }
                catch { return false; }
            }
            return false;
        }

        void Refill()
        {
            end = stream.Read(buffer, 0, buffer.Length);
            if (end <= 0) throw new EndOfStreamException();
            pos = 0;
            BytesRead += end;
        }

        public int Byte()
        {
            if (buffer != null)
            {
                if (pos == end) Refill();
                return buffer[pos++];
            }
            int b = stream.ReadByte();
            if (b < 0) throw new EndOfStreamException();
            BytesRead++;
            return b;
        }
        public int U16() { return (Byte() << 8) | Byte(); }
        public int I32() { return (U16() << 16) | U16(); }

        public void Read(byte[] dst, int pos, int length)
        {
            while (length > 0)
            {
                int n;
                if (this.pos < end || (buffer != null && length < buffer.Length))
                {
                    if (this.pos == end) Refill();
                    n = Math.Min(length, end - this.pos);
                    Buffer.BlockCopy(buffer, this.pos, dst, pos, n);
                    this.pos += n;
                }
                else
                {
                    n = stream.Read(dst, pos, length);
                    if (n <= 0) throw new EndOfStreamException();
                    BytesRead += n;
                }
                pos += n;
                length -= n;
            }
        }

        public byte[] Take(int length)
        {
            var data = new byte[length];
            Read(data, 0, length);
            return data;
        }

        public void SkipText()
        {
            int n = I32();
            if (n < 0 || n > 4194304) throw new InvalidDataException("远端消息过长。");
            SkipBytes(n);
        }

        public byte[] ReadTextBytes(int maxBytes)
        {
            int n = I32();
            if (n < 0 || n > 4194304) throw new InvalidDataException("远端消息过长。");
            if (n == 0) return new byte[0];
            if (n > maxBytes)
            {
                SkipBytes(n);
                return null;
            }
            return Take(n);
        }

        void SkipBytes(int n)
        {
            var discard = new byte[Math.Min(n, 8192)];
            while (n > 0)
            {
                int part = Math.Min(n, discard.Length);
                Read(discard, 0, part);
                n -= part;
            }
        }
    }

    // The network reader owns the canonical framebuffer. CopyRect always sees every prior update.
    internal sealed partial class Framebuffer : IDisposable
    {
        public int Width, Height;
        public readonly int Bpp;
        public readonly DirtyRegions Changes = new DirtyRegions();
        public byte[] Pixels;

        public Framebuffer(int w, int h, int bytesPerPixel = 4)
        {
            if (bytesPerPixel != 1 && bytesPerPixel != 2 && bytesPerPixel != 4)
                throw new ArgumentOutOfRangeException("bytesPerPixel");
            Bpp = bytesPerPixel;
            Resize(w, h);
        }

        public void Resize(int w, int h)
        {
            if (w < 1 || h < 1 || w > 8192 || h > 8192 || w * h > 21000000)
                throw new InvalidDataException("远端分辨率超出限制，请降低 Mac 的显示分辨率。");
            Width = w;
            Height = h;
            Pixels = new byte[w * h * Bpp];
            Changes.Clear();
            Changes.Add(0, 0, w, h);
        }

        public void ResetDirty()
        {
            Changes.Clear();
        }

        void Bounds(int x, int y, int w, int h)
        {
            if (x < 0 || y < 0 || w <= 0 || h <= 0 || x + w > Width || y + h > Height)
                throw new InvalidDataException("远端画面区域无效。");
        }

        public void Decode(Wire wire, int encoding, int x, int y, int w, int h)
        {
            Bounds(x, y, w, h);
            switch (encoding)
            {
                case 0: Raw(wire, x, y, w, h); break;
                case 1:
                    int sx = wire.U16(), sy = wire.U16();
                    Bounds(sx, sy, w, h);
                    // Copy in the direction that preserves overlapping rows.
                    for (int i = 0; i < h; i++)
                    {
                        int row = sy < y ? h - 1 - i : i;
                        Buffer.BlockCopy(Pixels, Offset(sx, sy + row), Pixels, Offset(x, y + row), w * Bpp);
                    }
                    break;
                case 5: Hextile(wire, x, y, w, h); break;
                case 6: Compressed(wire, x, y, w, h, false); break;
                case 16: Compressed(wire, x, y, w, h, true); break;
                default: throw new InvalidDataException("不支持远端使用的图像编码 " + encoding + "。");
            }
            Changes.Add(x, y, w, h);
        }

        int Offset(int x, int y) { return (y * Width + x) * Bpp; }

        void Raw(Wire wire, int x, int y, int w, int h)
        {
            if (w == Width) wire.Read(Pixels, Offset(0, y), w * h * Bpp);
            else for (int r = y; r < y + h; r++) wire.Read(Pixels, Offset(x, r), w * Bpp);
        }

        void Fill(int x, int y, int w, int h, byte[] color)
        {
            byte[] pixels = Pixels;
            int start = Offset(x, y);
            int end = start + w * Bpp;
            if (Bpp == 4)
            {
                byte c0 = color[0], c1 = color[1], c2 = color[2], c3 = color[3];
                for (int i = start; i < end; i += 4)
                {
                    pixels[i] = c0; pixels[i + 1] = c1; pixels[i + 2] = c2; pixels[i + 3] = c3;
                }
            }
            else if (Bpp == 1)
            {
                for (int i = start; i < end; ++i) pixels[i] = color[0];
            }
            else
            {
                byte c0 = color[0], c1 = color[1];
                for (int i = start; i < end; i += 2)
                {
                    pixels[i] = c0; pixels[i + 1] = c1;
                }
            }
            if (h > 1) RepeatRows(x, y, w, h);
        }

        void RepeatRows(int x, int y, int w, int h)
        {
            int start = Offset(x, y), stride = Width * Bpp, bytes = w * Bpp;
            for (int row = 1; row < h; row++)
                Buffer.BlockCopy(Pixels, start, Pixels, start + row * stride, bytes);
        }

        void Hextile(Wire wire, int x, int y, int w, int h)
        {
            byte[] bg = new byte[4], fg = new byte[4];
            for (int ty = y; ty < y + h; ty += 16)
            {
                int th = Math.Min(16, y + h - ty), span = x;
                for (int tx = x; tx < x + w; tx += 16)
                {
                    int tw = Math.Min(16, x + w - tx);
                    int flags = wire.Byte();
                    if ((flags & 1) == 0)
                    {
                        if ((flags & 2) != 0) wire.Read(bg, 0, Bpp);
                        if ((flags & 4) != 0) wire.Read(fg, 0, Bpp);
                        // Adjacent solid tiles may have different colors. Build their first
                        // scanline together and copy it down once per span, not per tile.
                        if ((flags & 8) == 0)
                        {
                            Fill(tx, ty, tw, 1, bg);
                            continue;
                        }
                    }
                    if (span < tx) RepeatRows(span, ty, tx - span, th);
                    span = tx + tw;
                    if ((flags & 1) != 0) { Raw(wire, tx, ty, tw, th); continue; }
                    Fill(tx, ty, tw, th, bg);
                    int count = wire.Byte();
                    for (int i = 0; i < count; i++)
                    {
                        if ((flags & 16) != 0) wire.Read(fg, 0, Bpp);
                        int pos = wire.Byte(), size = wire.Byte();
                        int dx = pos >> 4, dy = pos & 15, dw = (size >> 4) + 1, dh = (size & 15) + 1;
                        if (dx + dw > tw || dy + dh > th)
                            throw new InvalidDataException("远端图块尺寸无效。");
                        Fill(tx + dx, ty + dy, dw, dh, fg);
                    }
                }
                if (span < x + w) RepeatRows(span, ty, x + w - span, th);
            }
        }
    }
}
