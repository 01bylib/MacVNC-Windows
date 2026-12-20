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
        static byte[] HextileBand(int width, int y, int height, int bpp)
        {
            var data = new byte[16 + ((width+15)/16)*((height+15)/16)*(1+bpp)];
            data[3] = 1;
            data[6] = (byte)(y >> 8); data[7] = (byte)y;
            data[8] = (byte)(width >> 8); data[9] = (byte)width;
            data[10] = (byte)(height >> 8); data[11] = (byte)height;
            data[15] = 5;
            return data;
        }

        static void WaitForTick(FrameAlarm timer, long due)
        {
            long left = due - Stopwatch.GetTimestamp();
            if (left <= 0) return;
            if (!timer.Arm(left)) Thread.Sleep((int)Math.Ceiling(left*1000.0/Stopwatch.Frequency));
            else if (!timer.WaitOne(1000)) throw new TimeoutException("Source timer");
        }

        // Exercise TCP -> Hextile -> mailbox -> production pacer -> WPF bitmap.
        // Every tile changes with each input. This does not measure monitor scanout.
        static void Cadence(Shell window, int sourceRate, bool jitter = false, bool drag = false,
            int target = 60, bool variable = false)
        {
            const int width = 1920, height = 1080;
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var times = new List<long>();
            var output = new List<long>();
            int reused = 0;
            int previous = 0, duplicates = 0, mixed = 0;
            int bpp = drag ? 2 : 4;
            var parts = drag ? new [] { HextileBand(1280,0,160,bpp), HextileBand(1280,160,480,bpp),
                HextileBand(1280,640,160,bpp) } : new [] { HextileBand(width,0,height,bpp) };
            try
            {
                using (var client = new RfbClient(drag ? DisplayMode.Smooth : DisplayMode.Balanced))
                using (var password = new SecureString())
                using (var pacer = new FramePacer(window.Dispatcher, () => client.Frames.TryPresent(f =>
                {
                    if (!window.TryDisplayFrame(f)) return false;
                    int serial = f.Pixels[0] + (f.Pixels[1] << 8);
                    if (drag && (f.Pixels[160*width*bpp] != (byte)serial ||
                        f.Pixels[640*width*bpp] != (byte)serial)) mixed++;
                    if (serial <= previous) duplicates++;
                    previous = serial;
                    times.Add(Stopwatch.GetTimestamp());
                    return true;
                }, target), target, fresh =>
                {
                    window.OutputSlot(fresh);
                    if (!fresh) reused++;
                    output.Add(Stopwatch.GetTimestamp());
                }))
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
                        if (drag) client.SetDragging(true);
                        var loop = new DispatcherFrame();
                        Exception error = null;
                        int frames = variable ? 90 : sourceRate * 4;
                        var server = new Thread(() =>
                        {
                            try
                            {
                                using (var timer = new FrameAlarm())
                                {
                                    long start = Stopwatch.GetTimestamp();
                                    for (int i = 1; i <= frames; i++)
                                    {
                                        foreach (var data in parts)
                                        for (int p = 16; p < data.Length; p += bpp + 1)
                                        {
                                            data[p] = 2;
                                            data[p+1] = (byte)i;
                                            data[p+2] = (byte)(i>>8);
                                            if (bpp == 4) data[p+3] = (byte)(p+i);
                                        }
                                        // Repeat delays of 0,5,2,7,4,1,6,3 ms without changing the mean source rate.
                                        long delay = jitter ? ((i-1)*5 % 8) * Stopwatch.Frequency / 1000 : 0;
                                        long due = start + i * Stopwatch.Frequency / sourceRate + delay;
                                        if (variable)
                                        {
                                            // Alternate a second at 30 Hz and a second at 15 Hz, twice.
                                            int n = (i-1) % 45 + 1;
                                            long offset = n <= 30 ? n * Stopwatch.Frequency / 30 :
                                                Stopwatch.Frequency + (n-30) * Stopwatch.Frequency / 15;
                                            due = start + ((i-1) / 45) * 2 * Stopwatch.Frequency + offset + delay;
                                        }
                                        for (int part = 0; part < parts.Length; part++)
                                        {
                                            WaitForTick(timer, due + part * 2 * Stopwatch.Frequency / 1000);
                                            Send(stream, parts[part]);
                                            if (wire.Byte() != 3 || wire.Byte() != 1) throw new Exception("Expected incremental request");
                                            wire.Take(8);
                                        }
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
                        if (drag) Console.WriteLine("Split drag, 3 bands at +0/2/4 ms: {0} mixed out of {1} submissions", mixed, times.Count);
                        if (previous != frames || (!drag && duplicates != 0) ||
                            client.DecodedUpdates != frames * parts.Length || times.Count < 3)
                            throw new Exception("Missing last frame, duplicate presentation or incomplete stream");
                        int first = times.FindIndex(t => t - times[0] >= Stopwatch.Frequency / 2);
                        int last = times.Count - 1;
                        if (first < 0 || first >= last) throw new Exception("Insufficient samples");
                        var gaps = new double[last-first];
                        for (int i = first; i < last; i++)
                            gaps[i-first] = (times[i+1] - times[i]) * 1000.0 / Stopwatch.Frequency;
                        double rate = (last-first) * (double)Stopwatch.Frequency / (times[last] - times[first]);
                        double median = Median(gaps);
                        if (output.Count != reused + times.Count || reused == 0)
                            throw new Exception("Held slots reported as new pictures or no idle output");
                        int begin = output.FindIndex(t => t - output[0] >= Stopwatch.Frequency / 2);
                        int end = output.Count - 1;
                        var intervals = new double[end-begin];
                        for (int i = begin; i < end; i++)
                            intervals[i-begin] = (output[i+1] - output[i]) * 1000.0 / Stopwatch.Frequency;
                        double hz = (end-begin) * (double)Stopwatch.Frequency / (output[end]-output[begin]);
                        double typical = Median(intervals);
                        Console.WriteLine("Output {0} Hz target: {1:F2} Hz, median {2:F2} ms, p95 {3:F2} ms, max {4:F2} ms, " +
                            "{5} slots including {6} holds (300 ms idle tail)",
                            target, hz, typical, intervals[(int)Math.Ceiling(intervals.Length * .95)-1],
                            intervals[intervals.Length-1], output.Count, reused);
                        if (jitter) Console.Write("0-7 ms jitter, ");
                        Console.WriteLine("1080p Hextile target input {0}/s: decoded {1}, submitted {2}, " +
                            "{3:F2} FPS, median {4:F2} ms, p95 {5:F2} ms, max {6:F2} ms, duplicates {7}",
                            variable ? "15-30" : sourceRate.ToString(), client.DecodedUpdates, times.Count, rate, median,
                            gaps[(int)Math.Ceiling(gaps.Length * .95) - 1], gaps[gaps.Length-1], duplicates);
                    }
                }
            }
            finally { listener.Stop(); }
        }
    }
}
