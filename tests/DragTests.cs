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

        static void CheckAdaptiveBatch()
        {
            var batch = new UpdateBatch(1000,true);
            for (int move = 0; move < 3; move++)
            {
                int t = move * 48, x = 5*move;
                batch.Add(t,true,x,0,600,80,false,t,1);
                batch.Add(t+28,true,x,80,600,300,false,t+6,1);
                Check(batch.CanContinue(t+28,true) && batch.WaitUntil > t+28 && batch.Waited == 6,
                    "Body transfer does not spend the drag wait budget " + move);
                batch.Add(t+36,true,x,380,600,80,false,t+32,1);
                Check((batch.WaitUntil == 0) == (move == 2), "Learn translated three-piece pass " + move);
                batch.Clear();
            }
            batch.Add(144,true,15,0,600,80,false,144,1);
            batch.Add(170,true,15,80,600,300,false,148,1);
            batch.Add(178,true,15,380,600,250,false,173,1);
            Check(batch.WaitUntil > 178 && !batch.CanContinue(224,true), "Changed final shape cancels prediction and bounds pass");
            batch.Clear();
            for (int i=0; i<4; ++i)
            {
                batch.Add(260+32*i,true,0,0,640,440,false,260+32*i,2);
                if (i==3) Check(batch.WaitUntil == 0, "Stable single rectangle avoids holding finished image");
                batch.Clear();
            }
            batch.Add(400,true,0,0,640,440,false,400,3);
            Check(batch.WaitUntil > 400, "New drag cannot inherit the last motion's prediction");
            batch.Reset();
            for (int i=0; i<3; i++)
            {
                int t = i*65, width = i==1 ? 960 : 1280;
                batch.Add(t,true,0,160,width,480,false,t,4);
                batch.Add(t+9,true,0,0,width,160,false,t+2,4);
                Check(batch.StartsNextPass(5,0,width,160), "A returning non-leading strip starts a new pass " + i);
                batch.Add(t+24,true,0,640,width,160,false,t+16,4);
                batch.Clear();
            }
            batch.Add(200,true,8,0,1280,160,false,200,4);
            batch.Add(230,true,8,160,1280,480,false,206,4);
            Check(batch.WaitUntil > 230, "Missing lower strip cannot finish a reordered drag");
            batch.Add(240,true,8,640,1280,160,false,232,4);
            Check(batch.WaitUntil == 0, "Reordered regions finish immediately once coverage matches");
            batch.Reset();
            batch.Add(245,true,8,0,1280,160,false,245,4);
            Check(batch.WaitUntil > 245, "Resize drops the previous window layout");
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
                                if (move == 0 && i == 0)
                                {
                                    stream.Write(parts[i],0,16);
                                    Expect(wire, new byte[]{3,1,0,0,0,0,2,128,1,192}, "Smooth drag prefetch during pixel transfer");
                                    stream.Write(parts[i],16,parts[i].Length-16);
                                }
                                else
                                {
                                    Send(stream,parts[i]);
                                    if (!push) wire.Take(10);
                                }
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
