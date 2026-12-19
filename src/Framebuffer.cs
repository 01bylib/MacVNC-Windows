using System;
using System.IO;

namespace MacVNC
{
    internal sealed class Wire
    {
        readonly Stream stream;
        public Wire(Stream stream) { this.stream = stream; }

        public int Byte()
        {
            int b = stream.ReadByte();
            if (b < 0) throw new EndOfStreamException();
            return b;
        }
        public int U16() { return (Byte() << 8) | Byte(); }
        public int I32() { return (U16() << 16) | U16(); }

        public void Read(byte[] dst, int pos, int length)
        {
            while (length > 0)
            {
                int n = stream.Read(dst, pos, length);
                if (n <= 0) throw new EndOfStreamException();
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
            var buffer = new byte[Math.Min(n, 8192)];
            while (n > 0)
            {
                int part = Math.Min(n, buffer.Length);
                Read(buffer, 0, part);
                n -= part;
            }
        }
    }

    // The decoder owns the buffer. The UI copies the dirty region synchronously before the next update.
    internal sealed class Framebuffer
    {
        public int Width, Height;
        public int Left, Top, Right, Bottom;
        public byte[] Pixels;

        public Framebuffer(int w, int h) { Resize(w, h); }

        public void Resize(int w, int h)
        {
            if (w < 1 || h < 1 || w > 8192 || h > 8192 || w * h > 21000000)
                throw new InvalidDataException("远端分辨率超出限制，请降低 Mac 的显示分辨率。");
            Width = w;
            Height = h;
            Pixels = new byte[w * h * 4];
            Left = Top = 0;
            Right = w;
            Bottom = h;
        }

        public void ResetDirty()
        {
            Left = Width; Top = Height; Right = Bottom = 0;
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
                        Buffer.BlockCopy(Pixels, Offset(sx, sy + row), Pixels, Offset(x, y + row), w * 4);
                    }
                    break;
                case 5: Hextile(wire, x, y, w, h); break;
                default: throw new InvalidDataException("不支持远端使用的图像编码 " + encoding + "。");
            }
            Left = Math.Min(Left, x); Top = Math.Min(Top, y);
            Right = Math.Max(Right, x + w); Bottom = Math.Max(Bottom, y + h);
        }

        int Offset(int x, int y) { return (y * Width + x) * 4; }

        void Raw(Wire wire, int x, int y, int w, int h)
        {
            if (w == Width) wire.Read(Pixels, Offset(0, y), w * h * 4);
            else for (int r = y; r < y + h; r++) wire.Read(Pixels, Offset(x, r), w * 4);
        }

        void Fill(int x, int y, int w, int h, byte[] color)
        {
            int start = Offset(x, y);
            for (int i = start; i < start + w * 4; i += 4)
            {
                Pixels[i] = color[0]; Pixels[i+1] = color[1]; Pixels[i+2] = color[2]; Pixels[i+3] = color[3];
            }
            for (int row = 1; row < h; row++)
                Buffer.BlockCopy(Pixels, start, Pixels, start + row * Width * 4, w * 4);
        }

        void Hextile(Wire wire, int x, int y, int w, int h)
        {
            byte[] bg = new byte[4], fg = new byte[4];
            for (int ty = y; ty < y + h; ty += 16)
            for (int tx = x; tx < x + w; tx += 16)
            {
                int tw = Math.Min(16, x + w - tx), th = Math.Min(16, y + h - ty);
                int flags = wire.Byte();
                if ((flags & 1) != 0) { Raw(wire, tx, ty, tw, th); continue; }
                if ((flags & 2) != 0) wire.Read(bg, 0, 4);
                Fill(tx, ty, tw, th, bg);
                if ((flags & 4) != 0) wire.Read(fg, 0, 4);
                if ((flags & 8) == 0) continue;
                int count = wire.Byte();
                for (int i = 0; i < count; i++)
                {
                    if ((flags & 16) != 0) wire.Read(fg, 0, 4);
                    int pos = wire.Byte(), size = wire.Byte();
                    int dx = pos >> 4, dy = pos & 15, dw = (size >> 4) + 1, dh = (size & 15) + 1;
                    if (dx + dw > tw || dy + dh > th)
                        throw new InvalidDataException("远端图块尺寸无效。");
                    Fill(tx + dx, ty + dy, dw, dh, fg);
                }
            }
        }
    }
}
