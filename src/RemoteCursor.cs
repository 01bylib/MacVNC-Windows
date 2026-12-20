using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.Win32.SafeHandles;

namespace MacVNC
{
    // RFB Cursor pseudo-encoding (-239). Renders the server's cursor locally at native refresh rate
    // so moving the mouse does not trigger framebuffer updates or leave cursor ghosting.
    internal sealed class RemoteCursor
    {
        public const int MaxDimension = 512;
        public readonly int Width, Height, HotX, HotY, Bpp;
        public readonly byte[] Pixels, Mask;

        public RemoteCursor(int width, int height, int hotX, int hotY, int bpp, byte[] pixels, byte[] mask)
        {
            Width = width;
            Height = height;
            HotX = hotX;
            HotY = hotY;
            Bpp = bpp;
            Pixels = pixels;
            Mask = mask;
        }

        public static RemoteCursor Read(Wire wire, int hotX, int hotY, int w, int h, int bpp)
        {
            if (w < 0 || h < 0 || w > MaxDimension || h > MaxDimension)
                throw new InvalidDataException("远端光标尺寸无效。");
            int pixelBytes = w * h * bpp;
            int maskBytes = ((w + 7) / 8) * h;
            byte[] pixels = pixelBytes > 0 ? wire.Take(pixelBytes) : new byte[0];
            byte[] mask = maskBytes > 0 ? wire.Take(maskBytes) : new byte[0];
            return new RemoteCursor(w, h, hotX, hotY, bpp, pixels, mask);
        }

        public Cursor CreateWpfCursor(out bool owned)
        {
            owned = false;
            if (Width <= 0 || Height <= 0) return Cursors.None;
            int w = Width, h = Height;
            int maskStride = (w + 7) / 8;
            int winMaskStride = ((w + 15) / 16) * 2;
            byte[] bgra = new byte[w * h * 4];
            byte[] andMask = new byte[winMaskStride * h];
            bool anyVisible = false;

            for (int y = 0; y < h; ++y)
            {
                int srcMaskRow = y * maskStride;
                int dstMaskRow = y * winMaskStride;
                int srcRow = y * w * Bpp;
                int dstRow = y * w * 4;
                for (int x = 0; x < w; ++x)
                {
                    bool opaque = ((Mask[srcMaskRow + (x >> 3)] >> (7 - (x & 7))) & 1) != 0;
                    if (opaque)
                    {
                        anyVisible = true;
                        int d = dstRow + x * 4;
                        int s = srcRow + x * Bpp;
                        if (Bpp == 4)
                        {
                            bgra[d] = Pixels[s];
                            bgra[d + 1] = Pixels[s + 1];
                            bgra[d + 2] = Pixels[s + 2];
                            bgra[d + 3] = 255;
                        }
                        else if (Bpp == 1)
                        {
                            var color = Bgr233.ColorAt(Pixels[s]);
                            bgra[d] = color.B;
                            bgra[d + 1] = color.G;
                            bgra[d + 2] = color.R;
                            bgra[d + 3] = 255;
                        }
                        else
                        {
                            int v = Pixels[s] | (Pixels[s + 1] << 8);
                            int r5 = (v >> 11) & 31;
                            int g6 = (v >> 5) & 63;
                            int b5 = v & 31;
                            bgra[d] = (byte)((b5 << 3) | (b5 >> 2));
                            bgra[d + 1] = (byte)((g6 << 2) | (g6 >> 4));
                            bgra[d + 2] = (byte)((r5 << 3) | (r5 >> 2));
                            bgra[d + 3] = 255;
                        }
                    }
                    else
                    {
                        // Win32 AND mask: 1 = transparent, 0 = opaque.
                        andMask[dstMaskRow + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                    }
                }
            }
            if (!anyVisible) return Cursors.None;

            IntPtr colorBmp = IntPtr.Zero, maskBmp = IntPtr.Zero;
            try
            {
                var header = new BITMAPINFOHEADER
                {
                    biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER)),
                    biWidth = w,
                    biHeight = -h, // top-down DIB
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0 // BI_RGB
                };
                IntPtr bits;
                colorBmp = CreateDIBSection(IntPtr.Zero, ref header, 0, out bits, IntPtr.Zero, 0);
                if (colorBmp == IntPtr.Zero || bits == IntPtr.Zero) return Cursors.Arrow;
                Marshal.Copy(bgra, 0, bits, bgra.Length);

                maskBmp = CreateBitmap(w, h, 1, 1, andMask);
                if (maskBmp == IntPtr.Zero) return Cursors.Arrow;

                var info = new ICONINFO
                {
                    fIcon = false,
                    xHotspot = Math.Max(0, Math.Min(w - 1, HotX)),
                    yHotspot = Math.Max(0, Math.Min(h - 1, HotY)),
                    hbmMask = maskBmp,
                    hbmColor = colorBmp
                };
                IntPtr handle = CreateIconIndirect(ref info);
                if (handle == IntPtr.Zero) return Cursors.Arrow;
                owned = true;
                return CursorInteropHelper.Create(new SafeIconHandle(handle));
            }
            finally
            {
                if (colorBmp != IntPtr.Zero) DeleteObject(colorBmp);
                if (maskBmp != IntPtr.Zero) DeleteObject(maskBmp);
            }
        }

        sealed class SafeIconHandle : SafeHandleZeroOrMinusOneIsInvalid
        {
            public SafeIconHandle(IntPtr handle) : base(true) { SetHandle(handle); }
            protected override bool ReleaseHandle() { return DestroyIcon(handle); }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct BITMAPINFOHEADER
        {
            public int biSize;
            public int biWidth;
            public int biHeight;
            public short biPlanes;
            public short biBitCount;
            public int biCompression;
            public int biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public int biClrUsed;
            public int biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ICONINFO
        {
            public bool fIcon;
            public int xHotspot;
            public int yHotspot;
            public IntPtr hbmMask;
            public IntPtr hbmColor;
        }

        [DllImport("gdi32.dll")]
        static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER pbmi, uint usage,
            out IntPtr ppvBits, IntPtr hSection, uint offset);

        [DllImport("gdi32.dll")]
        static extern IntPtr CreateBitmap(int nWidth, int nHeight, uint cPlanes, uint cBitsPerPel, byte[] lpvBits);

        [DllImport("gdi32.dll")]
        static extern bool DeleteObject(IntPtr hObject);

        [DllImport("user32.dll")]
        static extern IntPtr CreateIconIndirect(ref ICONINFO piconinfo);

        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr hIcon);
    }
}
