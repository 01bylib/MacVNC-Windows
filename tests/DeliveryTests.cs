using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MacVNC
{
    internal static partial class Smoke
    {
        // Independent Node zlib fixtures, flushed with Z_SYNC_FLUSH after each rectangle.
        static byte[] Packet(string encoded)
        {
            var payload = Convert.FromBase64String(encoded);
            var length = BitConverter.GetBytes(IPAddress.HostToNetworkOrder(payload.Length));
            byte[] bytes = new byte[payload.Length + 4];
            Buffer.BlockCopy(length,0,bytes,0,4);
            Buffer.BlockCopy(payload,0,bytes,4,payload.Length);
            return bytes;
        }
        static Wire Data(params byte[] bytes) { return new Wire(new MemoryStream(bytes)); }

        static void DeliveryTests()
        {
            using (var f = new Framebuffer(256, 1))
            {
                f.Decode(Data(Packet("eJxiUHBK69lyj8siY9Y5FpuyTR8Mirb9cem7pVFxSq7kjFrTA4dFbDlX7FZJdPzKexJzLehCwKWwOynvqjhmaO0LedOmdCCBaZnPl3leP1ZE8R2pMfu0ocDo254WP6kXO7riTHieHVrQkOSmI/Lv1Y0Tu9YtmTNt0oQJk6bNWbJu14kbr/6J6LglNSw49IzHJK5rxwspv5Y934wKNnwyqznCF7Xih9e8Lz7LmBIOKLW9CdmnNYOj6l3KnbBLAReCrsU8yfvVIbHK7koO2yKHB01qZ0rkTlVo3Opz+bOtyODDpjIblnOzMiy47m3pSXNSYHh0bM2UuqwIDys9FRkxIQEBITEZFT0rj4isuilrjj1iGPX/qP9HsP8BAAAA//8=")),6,0,0,256,1);
                f.Resize(256,1);
                f.Decode(Data(Packet("GvX/qP9H/T9y/Q8AAAD//w==")),6,0,0,256,1);
                for (int i=0; i<1024; ++i)
                    if (f.Pixels[i] != (byte)(i*31+i*i)) throw new Exception("Zlib dictionary mismatch");
                Check(true, "Zlib dictionary reused across resize");
                f.Decode(Data(Packet("GvX/qP9H/T9y/Q8AAAD//w==")),6,0,0,256,1);
            }
            using (var f = new Framebuffer(256,256))
            {
                f.Decode(Data(Packet("eJzswTEBAAAAwqAW6x/V2w5AAQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAC8AQAA//8=")),6,0,0,256,256);
                Check(f.Pixels[262143]==22, "Large compressed rectangle");
                f.Decode(Data(Packet("7MExAQAAAMKgLPYvud8MwAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAATgAAAP//")),6,0,0,256,256);
                Check(f.Pixels[262143]==33, "Large compressed continuation");
            }
            using (var f = new Framebuffer(65,16))
            {
                f.Decode(Data(Packet("eJxilBfjBgAAAP//")),16,0,0,3,2);
                Check(f.Pixels[(65+2)*4]==31, "ZRLE solid");
                f.Decode(Data(Packet("eJxiZmJk4ORgZwAAAAD//w==")),6,0,0,2,1);
                Check(f.Pixels[4]==9, "Independent raw zlib stream");
                f.Decode(Data(Packet("YmBkYmZhZQMAAAD//w==")),16,1,1,2,1);
                Check(f.Pixels[66*4]==1 && f.Pixels[67*4+2]==6, "ZRLE compact pixels");
                f.Decode(Data(Packet("YmJmYmRjZXFYAAAAAP//")),16,0,0,3,2);
                Check(f.Pixels[0]==3 && f.Pixels[4]==6 && f.Pixels[65*4]==6 && f.Pixels[66*4]==3,
                    "ZRLE packed palette with row padding");
                f.Decode(Data(Packet("alDUMf/PwC2maA8AAAD//w==")),16,0,0,20,16);
                Check(f.Pixels[(12*65+15)*4]==33 && f.Pixels[(12*65+16)*4]==11, "ZRLE extended run");
                f.Decode(Data(Packet("auLm4RUVE29kZmAEAAAA//8=")),16,0,0,3,2);
                Check(f.Pixels[65*4]==21 && f.Pixels[66*4]==11 && f.Pixels[67*4]==21, "ZRLE palette runs");
                f.Decode(Data(Packet("YgTSjPIKigAAAAD//w==")),16,0,0,65,1);
                Check(f.Pixels[63*4]==21 && f.Pixels[64*4]==31, "ZRLE right edge");
                f.Decode(Data(Packet("EuNOZgAAAAD//w==")),6,1,1,1,1);
                Check(f.Pixels[66*4]==22, "Resume zlib between ZRLE rectangles");
            }
            using (var f = new Framebuffer(3,2,2))
            {
                f.Decode(Data(Packet("eJxiYPjxgF2eAQAAAP//")),16,0,0,3,1);
                Check(f.Pixels[1]==248 && f.Pixels[4]==31, "ZRLE 16-bit pixels");
                f.Decode(Data(14, 0,248, 224,7, 1,0x11,0),5,0,0,3,2);
                Check(f.Pixels[1]==248 && f.Pixels[8]==224, "16-bit Hextile");
                f.Decode(Data(0,1,0,1),1,0,0,1,1);
                Check(f.Pixels[0]==224 && f.Pixels[1]==7, "16-bit CopyRect");
            }
            using (var f = new Framebuffer(1,1))
                Reject<InvalidDataException>(() => f.Decode(Data(Packet("eJxqYGBkMgIAAAD//w==")),16,0,0,1,1), "ZRLE oversized run");
            using (var f = new Framebuffer(1,1))
                Reject<InvalidDataException>(() => f.Decode(Data(Packet("eJxiZmBgYGRkZGJiOgAAAAD//w==")),16,0,0,1,1), "ZRLE bad index");
            using (var f = new Framebuffer(1,1))
                Reject<InvalidDataException>(() => f.Decode(Data(Packet("eJxiZGJmYWVj5wAAAAD//w==")),6,0,0,1,1), "Extra inflated data");
            using (var f = new Framebuffer(1,1))
                Reject<InvalidDataException>(() => f.Decode(Data(127,255,255,255),6,0,0,1,1), "Bound compressed bytes");
            CheckHextileSpans(2);
            CheckHextileSpans(4);
            CheckMailbox();
            CheckMotion();
            CheckPacing();
            CheckMode("continuous",0);
            CheckMode("smooth",1);
            CheckMode("compatible",2);
        }

        static void CheckHextileSpans(int bpp)
        {
            // Two solid tiles, a raw tile, a subrectangle tile, a partial solid tile
            // and a two-row band reusing the background. Leave a one-pixel border.
            using (var data = new MemoryStream())
            using (var f = new Framebuffer(69, 20, bpp))
            {
                Action<int> color = value =>
                {
                    data.WriteByte((byte)value);
                    for (int k = 1; k < bpp; k++) data.WriteByte(0);
                };
                data.WriteByte(2); color(11);
                data.WriteByte(2); color(22);
                data.WriteByte(1);
                for (int i = 0; i < 256; i++) color(i);
                data.WriteByte(14); color(33); color(44);
                Send(data, 1,0x12,0x23);
                data.WriteByte(2); color(55);
                Send(data, 0,0,0,0,0);
                data.Position = 0;
                f.Decode(new Wire(data, 11),5,1,1,67,18);
                for (int y = -1; y <= 18; ++y)
                for (int x = -1; x <= 67; ++x)
                {
                    int expected = x < 0 || y < 0 || y == 18 || x == 67 ? 0 :
                        y >= 16 || x >= 64 ? 55 : x < 16 ? 11 : x < 32 ? 22 :
                        x < 48 ? y * 16 + x - 32 :
                        x >= 49 && x <= 51 && y >= 2 && y <= 5 ? 44 : 33;
                    if (f.Pixels[((y+1)*69+x+1)*bpp] != expected)
                        throw new Exception("Hextile span pixel mismatch");
                }
                Check(data.Position == data.Length, "Mixed Hextile spans at " + bpp*8 + " bpp");
            }
        }

        static void CheckMailbox()
        {
            var box = new FrameMailbox();
            var frame = new Framebuffer(3840,2160);
            frame.ResetDirty();
            frame.Decode(Data(71,0,0,0),0,0,0,1,1);
            Check(box.Publish(frame), "Only one initial UI notification");
            box.BeforeDecode(frame);
            frame.ResetDirty();
            frame.Decode(Data(83,0,0,0),0,3839,2159,1,1);
            Check(!box.Publish(frame), "Merge while UI is busy");
            Check(!box.TryPresent(f => false), "Busy renderer retains work");
            box.BeforeDecode(frame);
            frame.Pixels[0] = 1;
            Check(box.TryPresent(f => f.Changes.Count == 2 && f.Pixels[0] == 71 && f.Pixels[f.Pixels.Length-4] == 83),
                "Sparse corners and snapshot isolation");
            frame.Resize(100,100);
            Check(box.Publish(frame), "Next notification after presentation");
            box.BeforeDecode(frame);
            frame.Resize(3,2);
            Check(!box.Publish(frame) && box.TryPresent(f => f.Width == 3 && f.Changes.Count == 1),
                "Resize replaces queued dimensions");
            var r = new DirtyRegions();
            for (int i=0; i<1000; i++) r.Add(i*3, 0, 1, 1);
            Check(r.Count <= 32, "Bounded dirty list");
        }

        static void CheckMotion()
        {
            var output = new Outbox();
            for (int i=0; i<2000; ++i)
                if (!output.Push(new byte[]{5,0,(byte)(i>>8),(byte)i,0,0},true)) throw new Exception("Motion overflow");
            output.Push(new byte[]{5,1,0,1,0,2});
            output.Push(new byte[]{5,1,0,3,0,4},true);
            output.Push(new byte[]{5,1,0,4,0,5},true);
            output.Push(new byte[]{5,0,0,4,0,5});
            output.Push(new byte[]{5,8,0,4,0,5});
            output.Push(new byte[]{5,0,0,4,0,5});
            var batch = new byte[128];
            Check(output.Take(batch) == 36 && batch[2] == 7 && batch[3] == 207 && batch[7] == 1 &&
                batch[15] == 4 && batch[19] == 0 && batch[25] == 8 && batch[31] == 0, "Motion coalescing preserves drag and scroll");
            output.Close();
        }

        static void CheckPacing()
        {
            // A 1 kHz counter has a fractional number of ticks per frame.
            var clock = new FrameClock(1000);
            clock.Presented(0, 0);
            Check(clock.Due == 17, "First deadline rounds up, not down");
            for (int i = 1; i < 60000; i++)
                clock.Presented(clock.Due + i%3, clock.Due);
            Check(clock.Due == 1000000, "60 Hz without cumulative drift over 1000 seconds");
            clock.Presented(clock.Due + 500, clock.Due);
            Check(clock.Due == 1000517, "Do not burst after a stall");
            var jitter = new FrameClock(60000);
            int[] delay = { 0,5,2,7,4,1,6,3 };
            for (int i = 0; i < 600; i++)
            {
                long arrival = 1000*i + 60*delay[i%delay.Length];
                jitter.Presented(Math.Max(arrival,jitter.Due), arrival);
                if (i >= 3 && jitter.Due != 1000*(i+1)+420) throw new Exception("Unstable jitter phase");
            }
            Check(true, "Settle on 60 Hz under 0-7 ms of network jitter");

            int attempts = 0;
            var cancelled = new FramePacer(shell.Dispatcher, () => { attempts += 100; return true; });
            cancelled.Notify();
            cancelled.Dispose();
            using (var pacer = new FramePacer(shell.Dispatcher, () => ++attempts >= 2))
            {
                pacer.Notify();
                PumpUntil(() => attempts >= 2);
                Check(attempts == 2, "Busy bitmap retries and stale session notification is cancelled");
            }
        }

        static void CheckPush(NetworkStream stream, Wire wire, BitmapSource image)
        {
            byte[] pixels = new byte[24];
            Send(stream, 0,0,0,0); // empty update
            for (int i = 1; i <= 60; ++i)
                Send(stream, 0,0,0,1, 0,(byte)(i%3),0,0,0,1,0,1, 0,0,0,0, (byte)i,0,0,0);
            PumpUntil(() => { image.CopyPixels(pixels,12,0); return pixels[0] == 60; });
            Check(pixels[4] == 58 && pixels[8] == 59 && pixels[12] == 10, "Server push merges partial changes");
            var status = shell.Get<TextBlock>("Resolution");
            PumpUntil(() => status.Text.Contains("iB/s"));
            Check(status.Text.Contains("/60 FPS") && status.ToolTip.ToString().Contains("连续推送") &&
                status.ToolTip.ToString().Contains("解码"), "Show actual FPS, target, decoder rate and push mode");

            Send(stream,0,0,0,1, 0,0,0,0,0,5,0,4, 255,255,255,33);
            Expect(wire,new byte[]{150,1,0,0,0,0,0,5,0,4}, "Push region follows resize without per-frame polling");
            Expect(wire,new byte[]{3,0,0,0,0,0,0,5,0,4}, "Request full refresh during push");
            PumpUntil(() => status.Text.Contains("  0/60 FPS"));
            Check(shell.Get<Image>("Screen").Source == image, "Hold last image on empty or size-only update");
            var replacement = new byte[80];
            replacement[0] = 77;
            Send(stream, 0,0,0,1, 0,0,0,0,0,5,0,4, 0,0,0,0);
            Send(stream, replacement);
            PumpUntil(() => ((BitmapSource)shell.Get<Image>("Screen").Source).PixelWidth == 5);
            Send(stream,150);
            Expect(wire,new byte[]{3,1,0,0,0,0,0,5,0,4}, "Resume incremental updates when push ends");
            Send(stream, 0,0,0,1, 0,1,0,0,0,1,0,1, 0,0,0,0, 88,0,0,0);
            Expect(wire,new byte[]{3,1,0,0,0,0,0,5,0,4}, "Pull prefetch restored");
            var next = (BitmapSource)shell.Get<Image>("Screen").Source;
            PumpUntil(() => { next.CopyPixels(replacement,20,0); return replacement[4] == 88; });
            Check(replacement[0] == 77, "Post-push display preserves new desktop pixels");
        }

        static void CheckMode(string mode, int index)
        {
            var listener = new TcpListener(IPAddress.Loopback,0);
            listener.Start();
            try
            {
                var accept = listener.BeginAcceptTcpClient(null,null);
                shell.Get<ComboBox>("Quality").SelectedIndex = index;
                shell.Get<TextBox>("Port").Text = ((IPEndPoint)listener.LocalEndpoint).Port.ToString();
                shell.Get<PasswordBox>("Secret").Password = "password";
                shell.Get<CheckBox>("Remember").IsChecked = false;
                Click("Connect");
                PumpUntil(() => accept.IsCompleted);
                using (var peer = listener.EndAcceptTcpClient(accept))
                {
                    peer.ReceiveTimeout = 4000;
                    peer.NoDelay = true;
                    var stream = peer.GetStream();
                    var wire = new Wire(stream);
                    Hello(stream,wire,"003.008",mode);
                    PumpUntil(() => shell.Get<Image>("Screen").Source != null ||
                        shell.Get<StackPanel>("Form").Visibility == Visibility.Visible);
                    var image = (BitmapSource)shell.Get<Image>("Screen").Source;
                    Check(image != null && image.Format == (index == 1 ? PixelFormats.Bgr565 : PixelFormats.Bgr32),
                        "WPF mode " + mode);
                    if (index == 0) CheckPush(stream, wire, image);
                    if (index == 1)
                    {
                        byte[] bytes = new byte[12];
                        image.CopyPixels(bytes,6,0);
                        Check(bytes[1]==248 && bytes[4]==31, "Odd-width RGB565 frame");
                        Send(stream,0,0,0,1, 0,1,0,1,0,1,0,1, 0,0,0,6);
                        Send(stream,Packet("kmcAAAAA//8="));
                        PumpUntil(() => { image.CopyPixels(bytes,6,0); return bytes[8]==31; });
                        Check(bytes[1]==248 && bytes[10]==255, "RGB565 partial update");
                        var status = shell.Get<TextBlock>("Resolution");
                        PumpUntil(() => status.Text.Contains("iB/s"));
                        Check(status.Text.Contains("/60 FPS") && status.ToolTip.ToString().Contains("增量请求"),
                            "Live throughput counter and default pull mode");
                        // Stop pumping WPF while the reader processes a burst of disjoint changes.
                        wire.Take(10);
                        for (int i = 0; i < 60; ++i)
                        {
                            Send(stream, 0,0,0,1, 0,(byte)(i%3),0,0,0,1,0,1, 0,0,0,0, (byte)i,0);
                            wire.Take(10);
                        }
                        PumpUntil(() => { image.CopyPixels(bytes,6,0); return bytes[4] == 59; });
                        Check(bytes[0] == 57 && bytes[2] == 58 && bytes[8] == 31 && bytes[10] == 255,
                            "UI catches up after 60 updates without losing changed or unchanged pixels");
                    }
                    Click("Disconnect");
                }
            }
            finally { listener.Stop(); }
        }
    }
}
