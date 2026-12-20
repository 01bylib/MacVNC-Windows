using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security;
using System.Threading;
using System.Windows.Threading;

namespace MacVNC
{
    internal static partial class Benchmark
    {
        // A request-driven peer with independently delayed headers and payloads.
        // Each client pointer packet carries the serial that the peer paints into
        // every band. Count a latency sample only on a coherent bitmap write.
        static void DragLatency(Shell window, bool split, bool congested = false)
        {
            const int frames = 80, width = 1920, height = 1080;
            var parts = split ? new [] { HextileBand(1280,0,160,2), HextileBand(1280,160,480,2),
                HextileBand(1280,640,160,2) } : new [] { HextileBand(1280,0,800,2) };
            var reverse = split ? new [] { parts[1],parts[0],parts[2] } : parts;
            var narrow = new [] { HextileBand(960,0,160,2), HextileBand(960,160,480,2), HextileBand(960,640,160,2) };
            int mixed = 0, complete = 0, previous = 0;
            long first = 0, last = 0;
            var samples = new List<double>();
            var sent = new long[frames+1];
            var listener = new TcpListener(IPAddress.Loopback,0);
            listener.Start();
            try
            {
                using (var client = new RfbClient(DisplayMode.Smooth))
                using (var password = new SecureString())
                using (var pacer = new FramePacer(window.Dispatcher, () => client.Frames.TryPresent(f =>
                {
                    if (!window.TryDisplayFrame(f)) return false;
                    long now = Stopwatch.GetTimestamp();
                    int serial = f.Pixels[0];
                    if (serial != f.Pixels[160*width*2] || serial != f.Pixels[640*width*2])
                        mixed++;
                    else if (serial > previous)
                    {
                        complete++;
                        previous = serial;
                        if (serial > 5)
                        {
                            if (first == 0) first = now;
                            last = now;
                            samples.Add((now - Interlocked.Read(ref sent[serial])) * 1000.0 / Stopwatch.Frequency);
                        }
                    }
                    return true;
                }, FrameClock.DefaultRate), FrameClock.DefaultRate, window.OutputSlot))
                {
                    foreach (char c in "testonly") password.AppendChar(c);
                    client.Updated += pacer.Notify;
                    var accept = listener.BeginAcceptTcpClient(null, null);
                    client.Start(Device.Parse("127.0.0.1",((IPEndPoint)listener.LocalEndpoint).Port.ToString(),"",false),
                        new VncLogin(password));
                    if (!accept.AsyncWaitHandle.WaitOne(5000)) throw new TimeoutException("Drag peer connect");
                    using (var socket = listener.EndAcceptTcpClient(accept))
                    using (var received = new BlockingCollection<long>())
                    {
                        socket.NoDelay = true;
                        socket.ReceiveTimeout = socket.SendTimeout = 3000;
                        var stream = socket.GetStream();
                        var wire = new Wire(stream);
                        Handshake(stream, wire, width, height);
                        client.SetDragging(true);
                        Exception readError = null, sendError = null;
                        var loop = new DispatcherFrame();
                        var reader = new Thread(() =>
                        {
                            try
                            {
                                for (int i = 1; i <= frames; i++)
                                {
                                    byte[] move = wire.Take(6);
                                    if (move[0] != 5 || move[1] != 1 || move[3] != i) throw new InvalidDataException("Move order");
                                    received.Add(Stopwatch.GetTimestamp());
                                    foreach (var part in parts)
                                    {
                                        byte[] request = wire.Take(10);
                                        if (request[0] != 3 || request[1] != 1) throw new InvalidDataException("Request order");
                                        received.Add(Stopwatch.GetTimestamp());
                                    }
                                }
                            }
                            catch (Exception e) { readError = e; }
                            finally { received.CompleteAdding(); }
                        }) { IsBackground = true };
                        var server = new Thread(() =>
                        {
                            try
                            {
                                using (var alarm = new FrameAlarm())
                                {
                                    long start = Stopwatch.GetTimestamp();
                                    for (int i = 1; i <= frames; i++)
                                    {
                                        // On a slower link, alternate width and send the body first on some passes.
                                        var bands = !congested ? parts : i%9 < 3 ? reverse : i%9 < 6 ? narrow : parts;
                                        foreach (var data in bands)
                                        for (int p = 16; p < data.Length; p += 3)
                                        {
                                            data[p] = 2;
                                            data[p+1] = (byte)i;
                                        }
                                        // Never send faster than a simulated 60 Hz pointer.
                                        WaitForTick(alarm, start + i * Stopwatch.Frequency/60);
                                        Interlocked.Exchange(ref sent[i], Stopwatch.GetTimestamp());
                                        client.Pointer(i,77,1,true);
                                        long request = received.Take();
                                        for (int j = 0; j < bands.Length; ++j)
                                        {
                                            int idle = congested ? 9 + (i*7 + j*3) % 8 : 5 + (i*7 + j*3) % 6;
                                            int transfer = !split ? 12 : j == 1 ? 14 + i%6 : 4;
                                            int bandHeight = (bands[j][10] << 8) | bands[j][11];
                                            if (congested) transfer = bandHeight == 480 ? 20 + i%12 : 6 + i%3;
                                            WaitForTick(alarm, request + idle * Stopwatch.Frequency/1000);
                                            stream.Write(bands[j],0,16);
                                            WaitForTick(alarm, Stopwatch.GetTimestamp() + transfer * Stopwatch.Frequency/1000);
                                            stream.Write(bands[j],16,bands[j].Length-16);
                                            request = received.Take();
                                        }
                                    }
                                }
                                Thread.Sleep(250);
                            }
                            catch (Exception e) { sendError = e; }
                            finally { window.Dispatcher.BeginInvoke(new Action(() => loop.Continue = false)); }
                        }) { IsBackground = true };
                        reader.Start();
                        server.Start();
                        Dispatcher.PushFrame(loop);
                        server.Join();
                        reader.Join();
                        if (readError != null) throw readError;
                        if (sendError != null) throw sendError;
                        if (previous != frames || client.DecodedUpdates != frames*parts.Length)
                            throw new Exception("Missing final drag pixels");
                        samples.Sort();
                        int n = samples.Count;
                        Console.Write("{0}: complete {1}/{2}, mixed {3}",
                            congested ? "Variable slow split" : split ? "Slow split" : "Single rectangle", complete, frames, mixed);
                        if (n < 2) Console.WriteLine(", insufficient coherent samples");
                        else Console.WriteLine(", coherent FPS {0:F2}, pointer-to-bitmap median {1:F2} ms, p95 {2:F2} ms",
                            (n-1)*Stopwatch.Frequency/(double)(last-first),
                            samples[n/2], samples[(int)Math.Ceiling(.95*n)-1]);
                    }
                }
            }
            finally { listener.Stop(); }
        }
    }
}
