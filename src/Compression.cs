using System;
using System.IO;
using System.IO.Compression;

namespace MacVNC
{
    // RFB Zlib and ZRLE each own a persistent RFC 1950 stream. A rectangle is one
    // length-delimited flush, not a new DeflateStream. Never read into the next RFB header.
    internal sealed class RectangleInflater : Stream
    {
        Wire input;
        int remaining;
        DeflateStream inflater;
        Wire pixels;
        readonly byte[] probe = new byte[1];

        public Wire Begin(Wire source, int maxBytes)
        {
            int count = source.I32();
            if (count <= 0 || count > maxBytes)
                throw new InvalidDataException("压缩画面长度无效，请尝试兼容模式。");
            input = source;
            remaining = count;
            if (inflater == null)
            {
                if (count < 3) throw new InvalidDataException("压缩数据头不完整。");
                int header = source.U16();
                remaining -= 2;
                if ((header & 0x0f00) != 0x0800 || header >= 0x8000 || (header & 32) != 0 || header % 31 != 0)
                    throw new InvalidDataException("无效的 Zlib 数据头，请尝试兼容模式。");
                inflater = new DeflateStream(this, CompressionMode.Decompress, true);
                pixels = new Wire(inflater, 65536);
            }
            return pixels;
        }

        public void Finish()
        {
            if (pixels.HasBufferedData || inflater.Read(probe, 0, 1) != 0 || remaining != 0)
                throw new InvalidDataException("解压后的画面尺寸不符，请尝试兼容模式。");
            input = null;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = Math.Min(count, remaining);
            if (n > 0) input.Read(buffer, offset, n);
            remaining -= n;
            return n;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && inflater != null) inflater.Dispose();
            base.Dispose(disposing);
        }
        public override bool CanRead { get { return true; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return false; } }
        public override long Length { get { throw new NotSupportedException(); } }
        public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
        public override void Flush() { }
        public override void SetLength(long value) { throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
    }

    internal sealed partial class Framebuffer
    {
        RectangleInflater zlib, zrle;
        byte[] palette, rowData;

        public void Dispose()
        {
            if (zlib != null) zlib.Dispose();
            if (zrle != null) zrle.Dispose();
        }

        void Compressed(Wire source, int x, int y, int w, int h, bool tiled)
        {
            if (tiled && zrle == null)
            {
                zrle = new RectangleInflater();
                palette = new byte[128 * 4];
                rowData = new byte[64 * 3];
            }
            if (!tiled && zlib == null) zlib = new RectangleInflater();
            var decoder = tiled ? zrle : zlib;
            // Bound the compressed input and decode only the pixels implied by a validated rectangle.
            var wire = decoder.Begin(source, w * h * (Bpp + 2) + 65536);
            if (!tiled) Raw(wire, x, y, w, h);
            else
            {
                for (int ty = y; ty < y + h; ty += 64)
                    for (int tx = x; tx < x + w; tx += 64)
                        DecodeTile(wire, tx, ty, Math.Min(64, x+w-tx), Math.Min(64, y+h-ty));
            }
            decoder.Finish();
        }

        void DecodeTile(Wire wire, int x, int y, int w, int h)
        {
            int mode = wire.Byte(), colors = mode & 127, bpp = Bpp, cp = bpp == 4 ? 3 : bpp;
            byte[] dst = Pixels;
            int stride = Width * bpp;
            if (mode == 0)
            {
                if (bpp != 4) { Raw(wire, x, y, w, h); return; }
                byte[] src = rowData;
                int rowBytes = w * 3;
                int destRow = Offset(x, y);
                for (int j = 0; j < h; ++j, destRow += stride)
                {
                    wire.Read(src, 0, rowBytes);
                    int dest = destRow;
                    for (int k = 0; k < rowBytes; k += 3, dest += 4)
                    {
                        dst[dest] = src[k];
                        dst[dest + 1] = src[k + 1];
                        dst[dest + 2] = src[k + 2];
                    }
                }
                return;
            }
            if ((mode > 16 && mode < 128) || mode == 129)
                throw new InvalidDataException("无效的 ZRLE 图块类型。");
            byte[] pal = palette;
            for (int c = 0; c < colors; ++c) wire.Read(pal, c * 4, cp);
            if (mode == 1)
            {
                if (bpp == 4) pal[3] = 0;
                Fill(x, y, w, h, pal);
                return;
            }
            if (mode < 128)
            {
                int bits = colors == 2 ? 1 : colors <= 4 ? 2 : 4;
                int mask = (1 << bits) - 1;
                int destRow = Offset(x, y);
                if (bpp == 4)
                {
                    for (int j = 0; j < h; ++j, destRow += stride)
                    {
                        int packed = 0, dest = destRow;
                        for (int i = 0; i < w; ++i, dest += 4)
                        {
                            int shift = (i * bits) & 7;
                            if (shift == 0) packed = wire.Byte();
                            int index = (packed >> (8 - bits - shift)) & mask;
                            if (index >= colors) throw new InvalidDataException("无效的 ZRLE 颜色索引。");
                            int p = index << 2;
                            dst[dest] = pal[p];
                            dst[dest + 1] = pal[p + 1];
                            dst[dest + 2] = pal[p + 2];
                            dst[dest + 3] = 0;
                        }
                    }
                }
                else
                {
                    for (int j = 0; j < h; ++j, destRow += stride)
                    {
                        int packed = 0, dest = destRow;
                        for (int i = 0; i < w; ++i, dest += bpp)
                        {
                            int shift = (i * bits) & 7;
                            if (shift == 0) packed = wire.Byte();
                            int index = (packed >> (8 - bits - shift)) & mask;
                            if (index >= colors) throw new InvalidDataException("无效的 ZRLE 颜色索引。");
                            int p = index << 2;
                            dst[dest] = pal[p];
                            if (bpp == 2) dst[dest + 1] = pal[p + 1];
                        }
                    }
                }
                return;
            }
            int total = w * h, col = 0, row = 0;
            int tileOrigin = Offset(x, y);
            for (int at = 0; at < total;)
            {
                int p = 0;
                bool run = colors == 0;
                if (run) wire.Read(pal, 0, cp);
                else
                {
                    int code = wire.Byte();
                    int index = code & 127;
                    if (index >= colors) throw new InvalidDataException("无效的 ZRLE 颜色索引。");
                    p = index << 2;
                    run = (code & 128) != 0;
                }
                int length = 1;
                if (run)
                {
                    int extra;
                    do
                    {
                        extra = wire.Byte();
                        length += extra;
                        if (length > total - at) throw new InvalidDataException("无效的 ZRLE 像素长度。");
                    } while (extra == 255);
                }
                at += length;
                byte c0 = pal[p], c1 = pal[p + 1], c2 = pal[p + 2];
                while (length > 0)
                {
                    if (col == 0 && length >= w)
                    {
                        int fullRows = length / w;
                        int start = tileOrigin + row * stride;
                        int rowBytes = w * bpp;
                        int rowEnd = start + rowBytes;
                        if (bpp == 4)
                        {
                            for (int d = start; d < rowEnd; d += 4)
                            {
                                dst[d] = c0; dst[d + 1] = c1; dst[d + 2] = c2; dst[d + 3] = 0;
                            }
                        }
                        else if (bpp == 1)
                        {
                            for (int d = start; d < rowEnd; ++d) dst[d] = c0;
                        }
                        else
                        {
                            for (int d = start; d < rowEnd; d += 2)
                            {
                                dst[d] = c0; dst[d + 1] = c1;
                            }
                        }
                        for (int r = 1; r < fullRows; ++r)
                            Buffer.BlockCopy(dst, start, dst, start + r * stride, rowBytes);
                        row += fullRows;
                        length -= fullRows * w;
                        continue;
                    }
                    int count = Math.Min(length, w - col);
                    int dest = tileOrigin + row * stride + col * bpp;
                    int end = dest + count * bpp;
                    if (bpp == 4)
                    {
                        for (int d = dest; d < end; d += 4)
                        {
                            dst[d] = c0; dst[d + 1] = c1; dst[d + 2] = c2; dst[d + 3] = 0;
                        }
                    }
                    else if (bpp == 1)
                    {
                        for (int d = dest; d < end; ++d) dst[d] = c0;
                    }
                    else
                    {
                        for (int d = dest; d < end; d += 2)
                        {
                            dst[d] = c0; dst[d + 1] = c1;
                        }
                    }
                    col += count;
                    if (col == w) { col = 0; row++; }
                    length -= count;
                }
            }
        }
    }
}
