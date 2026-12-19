using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security;
using System.Threading;
using System.Windows.Threading;

namespace MacVNC
{
    internal static partial class Benchmark
    {
        // Exercise TCP -> Hextile -> mailbox -> production pacer -> WPF bitmap.
        // Every tile changes with each input. This does not measure monitor scanout.
        static void Cadence(Shell window, int sourceRate, bool jitter = false)
        {
            const int width = 1920, height = 1080;
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var times = new List<long>();
            int previous = 0, duplicates = 0;
            try
            {
                using (var client = new RfbClient(DisplayMode.Balanced))
                using (var password = new SecureString())
                using (var pacer = new FramePacer(window.Dispatcher, () => client.Frames.TryPresent(f =>
                {
                    if (!window.TryDisplayFrame(f)) return false;
                    int serial = f.Pixels[0] + (f.Pixels[1] << 8);
                    if (serial <= previous) duplicates++;
                    previous = serial;
                    times.Add(Stopwatch.GetTimestamp());
                    return true;
                })))
                {
                    client.Updated += pacer.Notify;
                    foreach (char c in "testonly") password.AppendChar(c);
                    client.Start(Device.Parse("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port.ToString(), "", false),
                        new VncLogin(password));
                    var accept = listener.BeginAcceptTcpClient(null, null);
                    if (!accept.AsyncWaitHandle.WaitOne(5000)) throw new TimeoutException("Cadence peer");
                    using (var socket = listener.EndAcceptTcpClient(accept))
                    {
                        socket.NoDelay = true;
                        socket.ReceiveTimeout = socket.SendTimeout = 3000;
                        var stream = socket.GetStream();
                        var wire = new Wire(stream);
                        Handshake(stream, wire, width, height);
                        var loop = new DispatcherFrame();
                        Exception error = null;
                        int frames = sourceRate * 4;
                        var server = new Thread(() =>
                        {
                            try
                            {
                                var data = new byte[16 + ((width+15)/16)*((height+15)/16)*5];
                                data[3] = 1;
                                data[8] = width >> 8; data[9] = width & 255;
                                data[10] = height >> 8; data[11] = height & 255;
                                data[15] = 5;
                                using (var timer = new FrameAlarm())
                                {
                                    long start = Stopwatch.GetTimestamp();
                                    for (int i = 1; i <= frames; i++)
                                    {
                                        for (int p = 16; p < data.Length; p += 5)
                                        {
                                            data[p] = 2;
                                            data[p+1] = (byte)i;
                                            data[p+2] = (byte)(i>>8);
                                            data[p+3] = (byte)(p+i);
                                        }
                                        // Repeat delays of 0,5,2,7,4,1,6,3 ms without changing the mean source rate.
                                        long delay = jitter ? ((i-1)*5 % 8) * Stopwatch.Frequency / 1000 : 0;
                                        long left = start + i * Stopwatch.Frequency / sourceRate + delay - Stopwatch.GetTimestamp();
                                        if (left > 0)
                                        {
                                            if (!timer.Arm(left))
                                                Thread.Sleep((int)Math.Ceiling(left*1000.0/Stopwatch.Frequency));
                                            else if (!timer.WaitOne(1000)) throw new TimeoutException("Source timer");
                                        }
                                        Send(stream, data);
                                        if (wire.Byte() != 3 || wire.Byte() != 1) throw new Exception("Expected incremental request");
                                        wire.Take(8);
                                    }
                                }
                                Thread.Sleep(300); // allow final presentation, verify no duplicate writes while idle
                            }
                            catch (Exception ex) { error = ex; }
                            finally { window.Dispatcher.BeginInvoke(new Action(() => loop.Continue = false)); }
                        }) { IsBackground = true };
                        server.Start();
                        Dispatcher.PushFrame(loop);
                        server.Join();
                        if (error != null) throw error;
                        if (previous != frames || duplicates != 0 || client.DecodedUpdates != frames || times.Count < 3)
                            throw new Exception("Missing last frame, duplicate presentation or incomplete stream");
                        int first = times.FindIndex(t => t - times[0] >= Stopwatch.Frequency / 2);
                        int last = times.Count - 1;
                        if (first < 0 || first >= last) throw new Exception("Insufficient samples");
                        var gaps = new double[last-first];
                        for (int i = first; i < last; i++)
                            gaps[i-first] = (times[i+1] - times[i]) * 1000.0 / Stopwatch.Frequency;
                        double rate = (last-first) * (double)Stopwatch.Frequency / (times[last] - times[first]);
                        double median = Median(gaps);
                        if (jitter) Console.Write("0-7 ms jitter, ");
                        Console.WriteLine("1080p Hextile target input {0}/s: decoded {1}, submitted {2}, " +
                            "{3:F2} FPS, median {4:F2} ms, p95 {5:F2} ms, max {6:F2} ms, duplicates {7}",
                            sourceRate, client.DecodedUpdates, times.Count, rate, median,
                            gaps[(int)Math.Ceiling(gaps.Length * .95) - 1], gaps[gaps.Length-1], duplicates);
                    }
                }
            }
            finally { listener.Stop(); }
        }
    }
}
