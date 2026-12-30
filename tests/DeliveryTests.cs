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
            CheckHextileSpans(1);
            CheckHextileSpans(2);
            CheckEconomy();
            CheckAdaptiveBatch();
            CheckHextileSpans(4);
            CheckMailbox();
            CheckMotion();
            CheckPointerThrottle();
            CheckRemoteCursor();
            CheckDragCoalesceAndCleanup();
            CheckDragSeams();
            CheckPacing();
            CheckWheel();
            CheckLanDiscovery();
            CheckClipboardAndShortcuts();
            CheckVaultScalingAndModeSwitch();
            CheckMode("continuous",0);
            CheckMode("smooth",1);
            CheckMode("compatible",2);
            CheckMode("economy",3);
        }

        static void CheckEconomy()
        {
            // Independent zlib fixtures for 3x2 ZRLE tiles.
            string[] packets = { "eJxiYLc4wPDfHgAAAP//", "eJxiYrdwWAAAAAD//w==",
                "eJxq+M/CzgAAAAD//w==", "eJxqYrdoYG5kBAAAAP//" };
            byte[][] expected = { new byte[] {7,56,192,0,255,63}, new byte[] {7,56,7,56,7,56},
                new byte[] {255,255,255,255,255,7}, new byte[] {7,7,7,7,56,56} };
            for (int i=0; i<packets.Length; ++i)
            using (var f = new Framebuffer(3,2,1))
            {
                f.Decode(Data(Packet(packets[i])),16,0,0,3,2);
                Check(BitConverter.ToString(f.Pixels) == BitConverter.ToString(expected[i]), "BGR233 ZRLE tile " + i);
            }
            var cursor = RemoteCursor.Read(Data(7,56,192,224),0,0,3,1,1);
            bool owned;
            var native = cursor.CreateWpfCursor(out owned);
            Check(owned && native != null, "BGR233 native cursor");
            if (owned) native.Dispose();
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

        static void CheckWheel()
        {
            var wheel = new WheelInput();
            Check(wheel.Speed == 4 && wheel.Add(120) == 4 && wheel.Add(-360) == -12, "Wheel default and signed multi-notch movement");
            Check(wheel.Add(0) == 0 && wheel.Add(15) == 0 && wheel.Add(15) == 1, "High resolution wheel fractions accumulate");
            Check(wheel.Add(-20) == 0 && wheel.Add(30) == 1, "Wheel reversal discards previous direction remainder");
            wheel.Add(29);
            wheel.Reset();
            Check(wheel.Add(1) == 0, "Wheel fractions cleared on release");
            foreach (int speed in new [] { 6,8,1,2,4 })
            {
                wheel.Cycle();
                Check(wheel.Speed == speed && wheel.Add(-120) == -speed, "Wheel multiplier " + speed);
            }
            Check(wheel.Add(120*12) == 48, "Fast flick keeps more than ten detents");
            Check(wheel.Add(int.MinValue) == -256 && wheel.Add(int.MaxValue) == 256, "Bound extreme wheel events");
            var queue = new Outbox();
            queue.Push(new byte[]{5,1,1,2,3,4}, true);
            queue.Push(RfbClient.WheelPacket(258,772,5,-2));
            queue.Push(new byte[]{5,0,2,3,4,5}, true);
            byte[] output = new byte[4096];
            Check(queue.Take(output) == 36 && BitConverter.ToString(output,6,24) ==
                "05-15-01-02-03-04-05-05-01-02-03-04-05-15-01-02-03-04-05-05-01-02-03-04",
                "Wheel burst preserves coordinates and held buttons between motion barriers");
            queue.Push(RfbClient.WheelPacket(0,0,0,256));
            Check(queue.Take(output) == 3072, "Largest wheel batch fits writer buffer");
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

        static void CheckPointerThrottle()
        {
            var throttle = new PointerThrottle(1000, 12);
            long delay;
            Check(throttle.Move(100, 10, 20, 1, out delay) && delay == 0, "First drag move sends immediately");
            Check(!throttle.Move(103, 15, 25, 1, out delay) && delay == 9, "Intermediate drag move deferred");
            Check(!throttle.Move(108, 30, 40, 1, out delay) && delay == 4, "Later drag move overwrites pending coordinate");
            int x, y;
            byte mask;
            Check(!throttle.TryFlush(110, false, out x, out y, out mask), "Non-forced flush waits for interval");
            Check(throttle.TryFlush(112, false, out x, out y, out mask) && x == 30 && y == 40 && mask == 1,
                "Trailing flush delivers final drag coordinate");
            Check(!throttle.Move(115, 50, 60, 1, out delay), "Subsequent move deferred within window");
            Check(throttle.TryFlush(116, true, out x, out y, out mask) && x == 50 && y == 60 && mask == 1,
                "Barrier flush delivers pending move before click or release");
            Check(throttle.Move(117, 50, 60, 0, out delay), "Button change bypasses pending same-button throttle");
            Check(!throttle.Move(130, 55, 65, 0, out delay, 40) && delay == 27, "Adaptive drag interval slows pointer flood");
            Check(throttle.Move(157, 60, 70, 0, out delay, 40) && delay == 0, "Adaptive drag interval fires on deadline");
        }

        static void CheckDragCoalesceAndCleanup()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                var accept = listener.BeginAcceptTcpClient(null, null);
                int publishCount = 0;
                int lastChangesCount = 0;
                int topPixel = 0, bottomPixel = 0;
                using (var client = new RfbClient(DisplayMode.Balanced))
                using (var pass = new System.Security.SecureString())
                {
                    foreach (char c in "password") pass.AppendChar(c);
                    client.Updated += () =>
                    {
                        client.Frames.TryPresent(f =>
                        {
                            publishCount++;
                            lastChangesCount = f.Changes.Count;
                            topPixel = f.Pixels[(100 * 800 + 100) * 4];
                            bottomPixel = f.Pixels[(250 * 800 + 100) * 4];
                            return true;
                        });
                    };
                    client.Start(Device.Parse("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port.ToString(), "", false),
                        new VncLogin(pass));
                    PumpUntil(() => accept.IsCompleted);
                    using (var peer = listener.EndAcceptTcpClient(accept))
                    {
                        peer.NoDelay = true;
                        peer.ReceiveTimeout = 4000;
                        var stream = peer.GetStream();
                        var wire = new Wire(stream);
                        // Handshake 800x600
                        Send(stream, System.Text.Encoding.ASCII.GetBytes("RFB 003.008\n"));
                        wire.Take(12);
                        Send(stream, 1, 2);
                        wire.Take(1);
                        Send(stream, new byte[16]);
                        wire.Take(16);
                        Send(stream, 0, 0, 0, 0);
                        wire.Take(1);
                        Send(stream, 3, 32, 2, 88); // 800x600
                        Send(stream, new byte[20]);
                        wire.Take(20);
                        wire.Take(2);
                        wire.Take(wire.U16() * 4);
                        Expect(wire, new byte[] { 3,0,0,0,0,0, 3,32, 2,88 }, "Drag test initial request");
                        // Send tiny initial pixel update so session is ready
                        Send(stream, 0,0,0,1, 0,0,0,0,0,1,0,1, 0,0,0,0, 1,2,3,0);
                        Expect(wire, new byte[] { 3,1,0,0,0,0, 3,32, 2,88 }, "Initial incremental request");
                        PumpUntil(() => publishCount == 1);

                        // Start dragging: early prefetch must pause while dragging!
                        client.SetDragging(true);
                        publishCount = 0;
                        // Send header for wide thin horizontal band: x=100, y=100, w=400, h=100 (Raw)
                        Send(stream, 0,0,0,1, 0,100, 0,100, 1,144, 0,100, 0,0,0,0);
                        bool earlyDuringDrag = peer.Client.Poll(25000, SelectMode.SelectRead);
                        Check(!earlyDuringDrag, "Early prefetch paused during active drag");
                        byte[] band1 = new byte[400 * 100 * 4];
                        band1[0] = 77;
                        Send(stream, band1);
                        Expect(wire, new byte[] { 3,1,0,0,0,0, 3,32, 2,88 }, "Request sent after drag band decode");

                        // Immediately send companion body (within 16ms drag-band coalesce window): x=100, y=200, w=400, h=300
                        Send(stream, 0,0,0,1, 0,100, 0,200, 1,144, 1,44, 0,0,0,0);
                        byte[] band2 = new byte[400 * 300 * 4];
                        band2[(50 * 400) * 4] = 88;
                        Send(stream, band2);
                        Expect(wire, new byte[] { 3,1,0,0,0,0, 3,32, 2,88 }, "Request sent after companion body");
                        PumpUntil(() => bottomPixel == 88);
                        Check(publishCount == 1 && topPixel == 77 && bottomPixel == 88,
                            "Split horizontal drag band coalesced with companion body into one frame");

                        // End drag -> no unsolicited post-drag non-incremental request storm.
                        client.SetDragging(false, true);
                        bool unsolicitedAfterDrag = peer.Client.Poll(220000, SelectMode.SelectRead);
                        Check(!unsolicitedAfterDrag, "No unsolicited post-drag non-incremental request emitted");

                        // Manual full refresh while 1 incremental request is already in flight:
                        // must not multiply concurrent request loops.
                        client.RequestFullRefresh();
                        client.RequestFullRefresh(); // ignored while another manual refresh is in flight
                        Expect(wire, new byte[] { 3,0, 0,0, 0,0, 3,32, 2,88 }, "Manual full refresh requests entire screen");

                        // Server answers both requests (non-coalescing): first response is absorbed, second emits only ONE incremental request.
                        Send(stream, 0,0,0,1, 0,0,0,0,0,1,0,1, 0,0,0,0, 11,0,0,0);
                        Check(!peer.Client.Poll(80000, SelectMode.SelectRead), "First extra response absorbed without spawning extra request");
                        Send(stream, 0,0,0,1, 0,1,0,0,0,1,0,1, 0,0,0,0, 22,0,0,0);
                        Expect(wire, new byte[] { 3,1, 0,0, 0,0, 3,32, 2,88 }, "Single incremental request resumed after absorbing extra response");
                        Check(!peer.Client.Poll(80000, SelectMode.SelectRead), "No duplicate in-flight request loop leaked");

                        // Server coalesces both requests into one response: pull watchdog restores single incremental loop after ~250 ms.
                        client.RequestFullRefresh();
                        Expect(wire, new byte[] { 3,0, 0,0, 0,0, 3,32, 2,88 }, "Second manual full refresh sent");
                        Send(stream, 0,0,0,1, 0,2,0,0,0,1,0,1, 0,0,0,0, 33,0,0,0);
                        Expect(wire, new byte[] { 3,1, 0,0, 0,0, 3,32, 2,88 }, "Pull watchdog restores incremental loop after coalesced response");
                    }
                }
            }
            finally { listener.Stop(); }
        }

        static void CheckRemoteCursor()
        {
            byte[] pixels32 = { 10,20,30,0, 40,50,60,0, 70,80,90,0, 100,110,120,0 };
            byte[] mask2x2 = { 0xC0, 0x80 }; // top row opaque, bottom-left opaque, bottom-right transparent
            var buf = new byte[pixels32.Length + mask2x2.Length];
            Buffer.BlockCopy(pixels32, 0, buf, 0, pixels32.Length);
            Buffer.BlockCopy(mask2x2, 0, buf, pixels32.Length, mask2x2.Length);
            var c32 = RemoteCursor.Read(Data(buf), 1, 1, 2, 2, 4);
            bool owned;
            var wpf32 = c32.CreateWpfCursor(out owned);
            Check(owned && wpf32 != null, "32-bit remote cursor builds owned native cursor");
            if (owned) wpf32.Dispose();

            byte[] pixels16 = { 0x1F, 0x00, 0xE0, 0x07, 0x00, 0xF8, 0xFF, 0xFF };
            var buf16 = new byte[pixels16.Length + mask2x2.Length];
            Buffer.BlockCopy(pixels16, 0, buf16, 0, pixels16.Length);
            Buffer.BlockCopy(mask2x2, 0, buf16, pixels16.Length, mask2x2.Length);
            var c16 = RemoteCursor.Read(Data(buf16), 99, 99, 2, 2, 2);
            var wpf16 = c16.CreateWpfCursor(out owned);
            Check(owned && wpf16 != null, "16-bit RGB565 remote cursor builds owned native cursor");
            if (owned) wpf16.Dispose();

            var empty = RemoteCursor.Read(Data(), 0, 0, 0, 0, 4);
            var wpfEmpty = empty.CreateWpfCursor(out owned);
            Check(!owned && wpfEmpty == System.Windows.Input.Cursors.None, "Empty remote cursor hides local pointer");

            Reject<InvalidDataException>(() => RemoteCursor.Read(Data(), 0, 0, 513, 1, 4), "Bound remote cursor size");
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

            var box = new FrameMailbox();
            var picture = new Framebuffer(4,1);
            picture.Pixels[0] = 12;
            box.Publish(picture);
            box.BeforeDecode(picture);
            picture.ResetDirty();
            picture.Decode(Data(13,0,0,0),0,0,0,1,1);
            box.Publish(picture);
            Check(!box.TryPresent(f => false), "Busy bitmap retains pending updates");
            Check(box.TryPresent(f => f.Pixels[0] == 13 && f.Changes[0].Width == 4),
                "Burst presents latest pixels and all pending changes");
            Check(!box.TryPresent(f => true), "No new presentation from empty mailbox");
            for (byte p = 1; p <= 3; p++)
            {
                box.BeforeDecode(picture);
                picture.ResetDirty();
                picture.Decode(Data(p,0,0,0),0,p,0,1,1);
                box.Publish(picture);
            }
            Check(box.TryPresent(f => f.Pixels[4] == 1 && f.Pixels[8] == 2 && f.Pixels[12] == 3 &&
                f.Changes.Count == 1 && f.Changes[0].Width == 3), "Overload skips stale frames and combines incremental damage");

            int attempts = 0;
            var cancelled = new FramePacer(shell.Dispatcher, () => { attempts += 100; return true; });
            cancelled.Notify();
            cancelled.Dispose();
            using (var pacer = new FramePacer(shell.Dispatcher, () => ++attempts >= 2))
            {
                for (int i = 0; i < 100; ++i) pacer.Notify();
                PumpUntil(() => attempts >= 2);
                Check(attempts == 2, "Coalesce notifications, retry a busy bitmap and ignore disposed sessions");
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                PumpUntil(() => elapsed.ElapsedMilliseconds > 120);
                Check(attempts == 2, "Static desktop causes no periodic render callbacks");
                pacer.SetPaused(true);
                pacer.Notify();
                elapsed.Restart();
                PumpUntil(() => elapsed.ElapsedMilliseconds > 60);
                Check(attempts == 2, "Minimized session defers pending pixels");
                pacer.SetPaused(false);
                PumpUntil(() => attempts > 2);
                Check(attempts == 3, "Restore shows pending pixels without a network round trip");
                pacer.SetPaused(true);
                pacer.SetPaused(false);
                elapsed.Restart();
                PumpUntil(() => elapsed.ElapsedMilliseconds > 60);
                Check(attempts == 3, "No wakeup when restoring an idle session");
            }
        }

        static void CheckPush(NetworkStream stream, Wire wire, BitmapSource image)
        {
            byte[] pixels = new byte[24];
            Send(stream, 0,0,0,0); // empty update
            // Send a 2x2 Cursor (-239) pseudo-rectangle before pixel updates.
            Send(stream, 0,0,0,1, 0,1,0,1, 0,2,0,2, 255,255,255,17,
                255,255,255,0, 0,0,0,0, 0,0,0,0, 255,255,255,0, 0xC0, 0x80);
            for (int i = 1; i <= 60; ++i)
                Send(stream, 0,0,0,1, 0,(byte)(i%3),0,0,0,1,0,1, 0,0,0,0, (byte)i,0,0,0);
            PumpUntil(() => { image.CopyPixels(pixels,12,0); return pixels[0] == 60; });
            Check(pixels[4] == 58 && pixels[8] == 59 && pixels[12] == 10, "Server push merges partial changes");
            var watch = shell.Get<CheckBox>("Watch");
            Check(watch.IsChecked == true && shell.Get<Image>("Screen").Cursor == null, "View-only keeps default local cursor");
            watch.IsChecked = false;
            watch.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            PumpUntil(() => shell.Get<Image>("Screen").Cursor != null);
            Check(shell.Get<Image>("Screen").Cursor != null, "Remote cursor applied on screen in control mode");
            watch.IsChecked = true;
            watch.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Check(shell.Get<Image>("Screen").Cursor == null, "Returning to view-only restores local cursor");
            var status = shell.Get<TextBlock>("Resolution");
            PumpUntil(() => status.Text.Contains("iB/s"));
            Check(!status.Text.Contains("Hz") && status.Text.Contains("新画面") && status.ToolTip.ToString().Contains("连续推送") &&
                status.ToolTip.ToString().Contains("本地光标") && status.ToolTip.ToString().Contains("解码"),
                "Show bitmap update rate, decoder rate, local cursor and push mode");

            Send(stream,0,0,0,1, 0,0,0,0,0,5,0,4, 255,255,255,33);
            Expect(wire,new byte[]{150,1,0,0,0,0,0,5,0,4}, "Push region follows resize without per-frame polling");
            Expect(wire,new byte[]{3,0,0,0,0,0,0,5,0,4}, "Request full refresh during push");
            PumpUntil(() => status.Text.Contains("新画面 0 FPS"));
            Check(!status.Text.Contains("Hz") && status.ToolTip.ToString().Contains("标准 VNC"),
                "Idle viewer reports zero updates and explains VNC limits");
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
                    Check(image != null && image.Format == (index == 3 ? PixelFormats.Indexed8 :
                        index == 1 ? PixelFormats.Bgr565 : PixelFormats.Bgr32),
                        "WPF mode " + mode);
                    if (index == 0) CheckPush(stream, wire, image);
                    if (index == 3)
                    {
                        var colors = image.Palette.Colors;
                        Check(colors.Count == 256 && colors[7] == Colors.Red && colors[56] == Colors.Lime &&
                            colors[192] == Colors.Blue && colors[255] == Colors.White, "WPF BGR233 primary colors");
                        var bytes = new byte[6];
                        image.CopyPixels(bytes,3,0);
                        Check(bytes[0] == 7 && bytes[3] == 0 && bytes[5] == 63, "Odd-width BGR233 Zlib frame");
                        Send(stream,0,0,0,1, 0,1,0,1,0,2,0,1, 0,0,0,1, 0,0,0,0);
                        PumpUntil(() => { image.CopyPixels(bytes,3,0); return bytes[4] == 7; });
                        Check(bytes[5] == 56 && bytes[2] == 192 && bytes[3] == 0, "Indexed8 partial CopyRect");
                    }
                    if (index == 1)
                    {
                        byte[] bytes = new byte[12];
                        image.CopyPixels(bytes,6,0);
                        Check(bytes[1]==248 && bytes[4]==31, "Odd-width RGB565 frame");
                        shell.BeginDrag();
                        Send(stream,0,0,0,1, 0,1,0,1,0,1,0,1, 0,0,0,6);
                        Send(stream,Packet("kmcAAAAA//8="));
                        PumpUntil(() => { image.CopyPixels(bytes,6,0); return bytes[8]==31; });
                        Check(bytes[1]==248 && bytes[10]==255, "RGB565 partial update");
                        var status = shell.Get<TextBlock>("Resolution");
                        PumpUntil(() => status.Text.Contains("iB/s"));
                        Check(status.Text.Contains("新画面") && status.ToolTip.ToString().Contains("增量请求"),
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
                        shell.FinishDrag(false);
                        PumpUntil(() => status.ToolTip != null && status.ToolTip.ToString().Contains("上次拖动"));
                        Check(status.ToolTip.ToString().Contains("等待分块") && status.ToolTip.ToString().Contains("最长画面间隔"),
                            "Retained drag statistics available after mouse release");
                    }
                    Click("Disconnect");
                    Check(shell.Get<TextBlock>("Resolution").ToolTip == null, "Clear session metrics on disconnect " + mode);
                }
            }
            finally { listener.Stop(); }
        }

        static void CheckLanDiscovery()
        {
            byte[] query = LanDiscovery.BuildQuery(LanDiscovery.ServiceType, 12, true);
            Check(query.Length > 20 && query[5] == 1 && query[query.Length - 2] == 0x80 && query[query.Length - 1] == 1,
                "mDNS unicast-response PTR query format");

            // Synthetic RFC 6762 response with compressed names: PTR + SRV + A (192.168.50.91:5900).
            var resp = new MemoryStream();
            Send(resp, 0,0, 0x84,0x00, 0,0, 0,1, 0,0, 0,2); // QR=1, AN=1, AR=2
            // Offset 12: _rfb._tcp.local (17 bytes: 4 _rfb 4 _tcp 5 local 0)
            Send(resp, 4, (byte)'_', (byte)'r', (byte)'f', (byte)'b',
                       4, (byte)'_', (byte)'t', (byte)'c', (byte)'p',
                       5, (byte)'l', (byte)'o', (byte)'c', (byte)'a', (byte)'l', 0);
            // PTR type=12, class=1, ttl=120, rdlen=13: "Studio Mac" + ptr to offset 12 (0xC0 0x0C)
            Send(resp, 0,12, 0,1, 0,0,0,120, 0,13);
            int instanceOffset = (int)resp.Position;
            Send(resp, 10, (byte)'S',(byte)'t',(byte)'u',(byte)'d',(byte)'i',(byte)'o',(byte)' ',(byte)'M',(byte)'a',(byte)'c',
                       0xC0, 0x0C);
            // Additional #1: SRV for instance (ptr to instanceOffset), port 5900 (0x17 0x0C), target "studio-mac.local"
            Send(resp, 0xC0, (byte)instanceOffset, 0,33, 0,1, 0,0,0,120, 0,19);
            Send(resp, 0,0, 0,0, 0x17, 0x0C);
            int hostOffset = (int)resp.Position;
            Send(resp, 10, (byte)'s',(byte)'t',(byte)'u',(byte)'d',(byte)'i',(byte)'o',(byte)'-',(byte)'m',(byte)'a',(byte)'c',
                       0xC0, 22); // offset 22 is "\x05local\x00"
            // Additional #2: A record for studio-mac.local -> 192.168.50.91
            Send(resp, 0xC0, (byte)hostOffset, 0,1, 0,1, 0,0,0,120, 0,4, 192,168,50,91);
            byte[] packet = resp.ToArray();

            var discovery = new LanDiscovery();
            Check(discovery.ParseResponse(packet, packet.Length), "Parse compressed mDNS PTR/SRV/A response");
            var found = discovery.Snapshot();
            Check(found.Count == 1 && found[0].Name == "Studio Mac" && found[0].Host == "studio-mac.local" &&
                found[0].Address == "192.168.50.91" && found[0].Port == 5900 && found[0].Endpoint == "192.168.50.91:5900",
                "Assemble discovered Mac endpoint");

            // Self-referencing compression pointer loop must be rejected safely without hanging.
            byte[] loopPacket = { 0,0, 0x84,0x00, 0,0, 0,1, 0,0, 0,0, 0xC0, 0x0C, 0,12, 0,1, 0,0,0,1, 0,0 };
            Check(!discovery.ParseResponse(loopPacket, loopPacket.Length), "Reject mDNS compression pointer loop");

            // UI integration: clicking a discovered Mac fills Host and Port.
            shell.ShowDiscoveredMacs(found);
            var lanItems = shell.Get<StackPanel>("LanItems");
            Check(lanItems.Children.Count == 1 && shell.Get<TextBlock>("LanStatus").Text.Contains("1"),
                "Populate discovered LAN Macs in popup");
            ((Button)lanItems.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(shell.Get<TextBox>("Host").Text == "192.168.50.91" && shell.Get<TextBox>("Port").Text == "5900",
                "Picking discovered Mac fills Host and Port");
            shell.Get<TextBox>("Host").Text = "127.0.0.1";
        }

        static void CheckClipboardAndShortcuts()
        {
            // Clipboard encoding/decoding + oversized outbox packet handling.
            byte[] asciiPkt = RfbClient.EncodeClipboardPacket("abc\r\ndef");
            Check(asciiPkt != null && asciiPkt[0] == 6 && asciiPkt[7] == 7 &&
                System.Text.Encoding.ASCII.GetString(asciiPkt, 8, 7) == "abc\ndef",
                "ClientCutText normalizes CRLF to LF");
            byte[] utf8Pkt = RfbClient.EncodeClipboardPacket("你好 Mac");
            Check(utf8Pkt != null && RfbClient.DecodeClipboardBytes(new byte[] { 0xE4,0xBD,0xA0,0xE5,0xA5,0xBD }) == "你好",
                "Clipboard UTF-8 encode and decode");
            Check(RfbClient.DecodeClipboardBytes(new byte[] { 0xE9 }) == "é",
                "Clipboard falls back to ISO-8859-1 for non-UTF-8 bytes");
            Check(RfbClient.EncodeClipboardPacket(new string('a', RfbClient.MaxClipboardBytes + 1)) == null,
                "Bound outbound clipboard payload");

            var bigOutbox = new Outbox();
            byte[] bigPayload = new byte[6000];
            bigPayload[0] = 6;
            bigPayload[5999] = 42;
            bigOutbox.Push(bigPayload);
            byte[] smallBatch = new byte[4096];
            byte[] oversized;
            int taken = bigOutbox.Take(smallBatch, out oversized);
            Check(taken == 6000 && oversized != null && oversized[5999] == 42, "Outbox delivers oversized clipboard packets");
            bigOutbox.Close();

            // Horizontal wheel packet buttons: right=64 (button 7), left=32 (button 6).
            byte[] hr = RfbClient.WheelPacket(10, 20, 0, 1, true);
            byte[] hl = RfbClient.WheelPacket(10, 20, 0, -1, true);
            Check(hr.Length == 12 && hr[1] == 64 && hr[7] == 0 && hl.Length == 12 && hl[1] == 32 && hl[7] == 0,
                "Horizontal wheel emits RFB buttons 6 and 7");

            // End-to-end TCP test for opt-in clipboard, SendChord, and HorizontalWheel.
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                var accept = listener.BeginAcceptTcpClient(null, null);
                string receivedClip = null;
                int frames = 0;
                using (var client = new RfbClient(DisplayMode.Balanced))
                using (var pass = new System.Security.SecureString())
                {
                    foreach (char c in "password") pass.AppendChar(c);
                    client.Updated += () => { client.Frames.TryPresent(f => { frames++; return true; }); };
                    client.ClipboardReceived += t => receivedClip = t;
                    client.Start(Device.Parse("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port.ToString(), "", false),
                        new VncLogin(pass));
                    PumpUntil(() => accept.IsCompleted);
                    using (var peer = listener.EndAcceptTcpClient(accept))
                    {
                        peer.NoDelay = true;
                        peer.ReceiveTimeout = 4000;
                        var stream = peer.GetStream();
                        var wire = new Wire(stream);
                        Send(stream, System.Text.Encoding.ASCII.GetBytes("RFB 003.008\n"));
                        wire.Take(12);
                        Send(stream, 1, 2); wire.Take(1);
                        Send(stream, new byte[16]); wire.Take(16);
                        Send(stream, 0,0,0,0); wire.Take(1);
                        Send(stream, 0,2, 0,1); Send(stream, new byte[20]);
                        wire.Take(20); wire.Take(2); wire.Take(wire.U16() * 4);
                        wire.Take(10); // initial full request
                        Send(stream, 0,0,0,1, 0,0,0,0,0,2,0,1, 0,0,0,0, 1,2,3,0, 4,5,6,0);
                        wire.Take(10); // incremental request
                        PumpUntil(() => frames == 1);

                        // Disabled by default: ServerCutText is ignored and SendClipboard is a no-op.
                        Check(!client.ClipboardEnabled, "Clipboard sync disabled by default");
                        Send(stream, 3,0,0,0, 0,0,0,4, (byte)'n',(byte)'o',(byte)'p',(byte)'e');
                        Send(stream, 0,0,0,1, 0,0,0,0,0,1,0,1, 0,0,0,0, 9,8,7,0);
                        wire.Take(10);
                        PumpUntil(() => frames == 2);
                        Check(receivedClip == null, "Disabled clipboard ignores ServerCutText");

                        // Enable clipboard -> receives ServerCutText and sends ClientCutText.
                        client.ClipboardEnabled = true;
                        byte[] zh = System.Text.Encoding.UTF8.GetBytes("复制测试");
                        Send(stream, 3,0,0,0, 0,0,0,(byte)zh.Length);
                        Send(stream, zh);
                        PumpUntil(() => receivedClip == "复制测试");
                        Check(receivedClip == "复制测试", "Enabled clipboard receives UTF-8 ServerCutText");

                        client.SendClipboard("hi\r\nmac");
                        Expect(wire, new byte[] { 6,0,0,0, 0,0,0,6, (byte)'h',(byte)'i',(byte)'\n',(byte)'m',(byte)'a',(byte)'c' },
                            "Enabled clipboard sends normalized ClientCutText");

                        // SendChord (Cmd+Space): down Cmd, down Space, up Space, up Cmd.
                        client.SendChord(0xffeb, 32);
                        Expect(wire, new byte[] {
                            4,1,0,0,0,0,255,235,
                            4,1,0,0,0,0,0,32,
                            4,0,0,0,0,0,0,32,
                            4,0,0,0,0,0,255,235
                        }, "SendChord emits press and reverse-release key sequence");

                        // HorizontalWheel right then left.
                        client.HorizontalWheel(1, 0, 0, 1);
                        client.HorizontalWheel(1, 0, 0, -1);
                        Expect(wire, new byte[] {
                            5,64,0,1,0,0, 5,0,0,1,0,0,
                            5,32,0,1,0,0, 5,0,0,1,0,0
                        }, "HorizontalWheel transmits buttons 7 and 6");
                    }
                }
            }
            finally { listener.Stop(); }
        }

        static void CheckVaultScalingAndModeSwitch()
        {
            // DPAPI credential vault round trip and ciphertext verification.
            string vaultPath = Path.GetFullPath(Path.Combine("build", Guid.NewGuid().ToString("N") + ".credentials.dat"));
            try
            {
                var testVault = new CredentialVault(vaultPath);
                using (var sec = new System.Security.SecureString())
                {
                    foreach (char c in "Secret-密码99!") sec.AppendChar(c);
                    testVault.Save("192.168.50.91:5900", false, "alex", sec);
                }
                Check(File.Exists(vaultPath) && testVault.HasAny("192.168.50.91:5900"), "DPAPI vault persists encrypted file");
                string rawDisk = System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(vaultPath));
                Check(!rawDisk.Contains("Secret-") && !rawDisk.Contains("alex"), "DPAPI vault contains no plaintext credentials");
                string loadedUser;
                System.Security.SecureString loadedSecret;
                Check(testVault.TryLoad("192.168.50.91:5900", false, out loadedUser, out loadedSecret), "DPAPI vault decrypts saved credential");
                using (loadedSecret)
                    Check(loadedUser == "alex" && CredentialVault.FromSecureString(loadedSecret) == "Secret-密码99!",
                        "DPAPI vault preserves UTF-8 secret");
                testVault.RemoveAll("192.168.50.91:5900");
                Check(!testVault.HasAny("192.168.50.91:5900") && !File.Exists(vaultPath), "DPAPI vault purges deleted device credentials");
            }
            finally { if (File.Exists(vaultPath)) File.Delete(vaultPath); }

            // Fast bilinear scaling enabled by default, with toggle to sharp HighQuality.
            var screenEl = shell.Get<Image>("Screen");
            Check(RenderOptions.GetBitmapScalingMode(screenEl) == BitmapScalingMode.LowQuality &&
                shell.Get<Button>("SharpScale").Content.ToString() == "平滑", "Fast bilinear scaling enabled by default");
            Click("SharpScale");
            Check(RenderOptions.GetBitmapScalingMode(screenEl) == BitmapScalingMode.HighQuality &&
                shell.Get<Button>("SharpScale").Content.ToString() == "清晰", "Toggle scaling to sharp HighQuality");
            Click("SharpScale");
            Check(RenderOptions.GetBitmapScalingMode(screenEl) == BitmapScalingMode.LowQuality &&
                shell.Get<Button>("SharpScale").Content.ToString() == "平滑", "Toggle scaling back to smooth bilinear");

            // End-to-end live mode switch inside Viewer (Smooth 16-bit -> Balanced 32-bit without re-entering password).
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                var accept1 = listener.BeginAcceptTcpClient(null, null);
                shell.Get<ComboBox>("Quality").SelectedIndex = 1; // Smooth
                shell.Get<TextBox>("Port").Text = ((IPEndPoint)listener.LocalEndpoint).Port.ToString();
                shell.Get<PasswordBox>("Secret").Password = "password";
                shell.Get<CheckBox>("Remember").IsChecked = false;
                shell.Get<CheckBox>("RememberSecret").IsChecked = false;
                Click("Connect");
                PumpUntil(() => accept1.IsCompleted);
                using (var peer1 = listener.EndAcceptTcpClient(accept1))
                {
                    peer1.ReceiveTimeout = 4000;
                    peer1.NoDelay = true;
                    var s1 = peer1.GetStream();
                    Hello(s1, new Wire(s1), "003.008", "smooth");
                    PumpUntil(() => shell.Get<Image>("Screen").Source != null);
                    Check(((BitmapSource)shell.Get<Image>("Screen").Source).Format == PixelFormats.Bgr565 &&
                        shell.Get<Button>("ModeSwitch").Content.ToString().Contains("流畅"),
                        "Connected initially in Smooth mode");

                    var accept2 = listener.BeginAcceptTcpClient(null, null);
                    shell.SwitchMode(DisplayMode.Balanced);
                    PumpUntil(() => accept2.IsCompleted);
                    using (var peer2 = listener.EndAcceptTcpClient(accept2))
                    {
                        peer2.ReceiveTimeout = 4000;
                        peer2.NoDelay = true;
                        var s2 = peer2.GetStream();
                        Hello(s2, new Wire(s2), "003.008", "ok");
                        PumpUntil(() => shell.Get<Image>("Screen").Source != null &&
                            ((BitmapSource)shell.Get<Image>("Screen").Source).Format == PixelFormats.Bgr32);
                        Check(shell.Get<Button>("ModeSwitch").Content.ToString().Contains("均衡"),
                            "Live in-session mode switch reconnected to Balanced 32-bit without password prompt");
                        Click("Disconnect");
                    }
                }

                // Unexpected disconnect auto-refills remembered DPAPI password for one-click reconnect.
                int refillPort = ((IPEndPoint)listener.LocalEndpoint).Port;
                string refillAddr = "127.0.0.1:" + refillPort;
                string testVaultPath = Path.ChangeExtension(data, ".credentials.dat");
                try
                {
                    var accept3 = listener.BeginAcceptTcpClient(null, null);
                    shell.Get<ComboBox>("Quality").SelectedIndex = 1;
                    shell.Get<TextBox>("Port").Text = refillPort.ToString();
                    shell.Get<PasswordBox>("Secret").Password = "password";
                    shell.Get<CheckBox>("Remember").IsChecked = false;
                    shell.Get<CheckBox>("RememberSecret").IsChecked = true;
                    Click("Connect");
                    PumpUntil(() => accept3.IsCompleted);
                    using (var peer3 = listener.EndAcceptTcpClient(accept3))
                    {
                        peer3.ReceiveTimeout = 4000;
                        peer3.NoDelay = true;
                        var s3 = peer3.GetStream();
                        Hello(s3, new Wire(s3), "003.008", "smooth");
                        PumpUntil(() => shell.Get<Image>("Screen").Source != null &&
                            shell.Get<Grid>("Viewer").Visibility == Visibility.Visible);
                    }
                    PumpUntil(() => shell.Get<StackPanel>("Form").Visibility == Visibility.Visible);
                    Check(shell.Get<TextBlock>("Error").Text.Contains("连接") &&
                        shell.Get<PasswordBox>("Secret").Password == "password" &&
                        shell.Get<CheckBox>("RememberSecret").IsChecked == true,
                        "Unexpected disconnect auto-refills remembered DPAPI password");
                }
                finally
                {
                    new CredentialVault(testVaultPath).RemoveAll(refillAddr);
                    shell.Get<CheckBox>("RememberSecret").IsChecked = false;
                    shell.Get<PasswordBox>("Secret").Password = "";
                    if (File.Exists(testVaultPath)) File.Delete(testVaultPath);
                }
            }
            finally { listener.Stop(); }
        }
    }
}
