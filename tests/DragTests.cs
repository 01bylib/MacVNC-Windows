using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security;
using System.Text;
using System.Threading;

namespace MacVNC
{
    internal static partial class Smoke
    {
        // 640 x 448 RGB565 desktop. A blue 320 px wide window moves horizontally
        // from x=64 to x=224 (or back). Each band is a separate, legal RFB update.
        static byte[] DragSlice(int y, int height, int left)
        {
            using (var data = new MemoryStream())
            {
                Send(data, 0,0,0,1, 0,0,(byte)(y>>8),(byte)y, 2,128,(byte)(height>>8),(byte)height, 0,0,0,5);
                for (int row = 0; row < height; row += 16)
                for (int x = 0; x < 640; x += 16)
                    Send(data, 2, (byte)(x >= left && x < left + 320 ? 31 : 0), 0);
                return data.ToArray();
            }
        }

        static int WindowPosition(Framebuffer f, int y)
        {
            int left = f.Pixels[(y*640+100)*2], right = f.Pixels[(y*640+500)*2];
            return left == 31 && right == 0 ? 64 : left == 0 && right == 31 ? 224 : -1;
        }

        static void DragGap(FrameAlarm alarm)
        {
            if (alarm.Arm(System.Diagnostics.Stopwatch.Frequency * 2 / 1000))
            {
                if (!alarm.WaitOne(1000)) throw new TimeoutException("Drag fixture timer");
            }
            else Thread.Sleep(1);
        }

        static void CheckBatchLimits()
        {
            var batch = new UpdateBatch(1000);
            batch.Add(0, false, 20, 10, 700, 90, false);
            Check(batch.WaitUntil == 0 && !batch.CanContinue(4, false), "No extra waiting outside drags");
            batch.Clear();
            batch.Add(100, true, 0, 0, 800, 600, true);
            Check(!batch.CanContinue(100, true), "Complete drag desktop is immediately eligible");
            batch.Clear();
            batch.Add(200, true, 0, 0, 32, 32, false);
            Check(batch.WaitUntil == 0, "Small drag damage alone bypasses waiting");
            batch.Clear();
            batch.Add(300, true, 0, 0, 75, 500, false);
            Check(batch.WaitUntil == 320 && !batch.CanContinue(301, false), "Vertical strip waits only during drag");
            Check(batch.StartsNextPass(2, 1, 75, 500), "Do not halve cadence for repeated single strips");
            batch.Add(314, true, 75, 0, 320, 500, false);
            batch.Add(320, true, 395, 0, 64, 500, false);
            Check(batch.WaitUntil == 324 && !batch.CanContinue(324, true), "Shared 24 ms drag wait budget");
            Check(!batch.StartsNextPass(459, 0, 75, 500) && batch.StartsNextPass(6, 0, 75, 500),
                "Revisiting leading strip separates successive motions");
            batch.Clear();
            batch.Add(500, true, 10, 0, 400, 350, false);
            Check(batch.WaitUntil == 508 && !batch.StartsNextPass(10, 350, 400, 65),
                "Large first piece allows a late title bar");
        }

        static void CheckDragSeams()
        {
            CheckBatchLimits();
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                int published = 0, mixed = 0, complete = -1;
                using (var client = new RfbClient(DisplayMode.Smooth))
                using (var pass = new SecureString())
                using (var gap = new FrameAlarm())
                {
                    var accept = listener.BeginAcceptTcpClient(null, null);
                    foreach (char c in "password") pass.AppendChar(c);
                    client.Updated += () => client.Frames.TryPresent(f =>
                    {
                        int top = WindowPosition(f, 40);
                        int middle = WindowPosition(f, 230);
                        int bottom = WindowPosition(f, 400);
                        Interlocked.Increment(ref published);
                        if (top < 0 || top != middle || middle != bottom) Interlocked.Increment(ref mixed);
                        else Volatile.Write(ref complete, top);
                        return true;
                    });
                    client.Start(Device.Parse("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port.ToString(), "", false),
                        new VncLogin(pass));
                    PumpUntil(() => accept.IsCompleted);
                    using (var peer = listener.EndAcceptTcpClient(accept))
                    {
                        peer.NoDelay = true;
                        peer.ReceiveTimeout = 4000;
                        var stream = peer.GetStream();
                        var wire = new Wire(stream);
                        Send(stream, Encoding.ASCII.GetBytes("RFB 003.008\n"));
                        wire.Take(12);
                        Send(stream, 1,2);
                        wire.Take(1);
                        Send(stream, new byte[16]);
                        wire.Take(16);
                        Send(stream, 0,0,0,0);
                        wire.Take(1);
                        Send(stream, 2,128,1,192);
                        Send(stream, new byte[20]);
                        wire.Take(20);
                        wire.Take(2);
                        wire.Take(wire.U16()*4);
                        wire.Take(10);
                        Send(stream, DragSlice(0,448,64));
                        wire.Take(10);
                        PumpUntil(() => Volatile.Read(ref complete) == 64);
                        client.SetDragging(true);
                        for (int move = 0; move < 4; ++move)
                        {
                            bool push = move >= 2;
                            if (move == 2)
                            {
                                Send(stream,150);
                                Expect(wire, new byte[]{150,1,0,0,0,0,2,128,1,192}, "Drag fixture switches to push");
                            }
                            int target = move % 2 == 0 ? 224 : 64;
                            var top = DragSlice(0,80,target);
                            var body = DragSlice(80,288,target);
                            var bottom = DragSlice(368,80,target);
                            var parts = move % 2 == 0 ? new [] { top,body,bottom } : new [] { body,bottom,top };
                            for (int i = 0; i < parts.Length; ++i)
                            {
                                Send(stream,parts[i]);
                                if (!push) wire.Take(10);
                                if (i == 0 && move % 2 == 1) Send(stream,2); // Bell is not a picture boundary.
                                if (i < 2) DragGap(gap);
                            }
                            PumpUntil(() => Volatile.Read(ref complete) == target);
                        }
                        Check(mixed == 0 && published == 5, "Four split window moves, mixed frames " + mixed +
                            ", publications " + published + " including initial image");
                        // No inter-move pause. A new leading strip must not overwrite the
                        // previous picture's top while its lower part is still current.
                        using (var burst = new MemoryStream())
                        {
                            for (int i = 0; i < 4; i++)
                            {
                                int target = (i & 1) == 0 ? 224 : 64;
                                Send(burst, DragSlice(16,64,target));
                                Send(burst, DragSlice(80,288,target));
                                Send(burst, DragSlice(368,64,target));
                            }
                            Send(stream, burst.ToArray());
                        }
                        PumpUntil(() => Volatile.Read(ref published) >= 9 && Volatile.Read(ref complete) == 64);
                        Check(mixed == 0 && published == 9, "Back-to-back partial moves never combine different positions");
                        client.SetDragging(false);
                    }
                }
            }
            finally { listener.Stop(); }
        }
    }
}
