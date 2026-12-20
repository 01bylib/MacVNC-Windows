using System;
using System.IO;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MacVNC
{
    // Synthetic local workloads, independent of the refresh rate of the monitor or a real Mac.
    internal static partial class Benchmark
    {
        [STAThread]
        public static int Main(string[] args)
        {
            try
            {
                Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                var window = new Shell(Path.GetFullPath("build/benchmark-devices.json"));
                window.StartViewer(Device.Parse("127.0.0.1", "5900", "", true));
                if (args.Length > 0 && args[0] == "--drag")
                {
                    DragLatency(window, false);
                    DragLatency(window, true);
                    DragLatency(window, true, true);
                    return 0;
                }
                Run(window, "two corners 4K", 3840, 2160, 0, true);
                Run(window, "Raw 1080p", 1920, 1080, 0, false);
                Run(window, "solid Hextile 1080p", 1920, 1080, 5, false);
                Timing();
                foreach (int hz in new [] { 120, 60, 30 }) Cadence(window, hz);
                Cadence(window, 60, true);
                Cadence(window, 60, false, true);
                Cadence(window, 30, true);
                Cadence(window, 30, true, false, 60, true);
                Cadence(window, 30, true, false, 30, true);
                if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MACVNC_TEST_NODE"))) CompareModes();
                else Console.WriteLine("Node.js unavailable, skipping the optional compression sample.");
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }

        static double Median(double[] samples)
        {
            Array.Sort(samples);
            return samples[samples.Length / 2];
        }

        static void Run(Shell window, string name, int w, int h, int encoding, bool sparse)
        {
            var f = new Framebuffer(w,h);
            window.DisplayFrame(f);
            int bytes = sparse ? 2*64*64*4 : encoding == 0 ? w*h*4 : 5*((w+15)/16)*((h+15)/16);
            var data = new byte[bytes];
            if (encoding == 5)
                for (int i = 0; i < bytes; i += 5) { data[i] = 2; data[i+1] = (byte)i; }
            var stream = new MemoryStream(data);
            var wire = new Wire(stream);
            var decode = new double[81];
            var draw = new double[decode.Length];
            var timer = Stopwatch.StartNew();
            for (int i = -10; i < decode.Length; i++)
            {
                stream.Position = 0;
                if (encoding == 0) data[0] = (byte)i;
                timer.Restart();
                f.ResetDirty();
                if (sparse)
                {
                    f.Decode(wire,0,0,0,64,64);
                    f.Decode(wire,0,w-64,h-64,64,64);
                }
                else f.Decode(wire,encoding,0,0,w,h);
                if (i >= 0) decode[i] = timer.Elapsed.TotalMilliseconds;
                timer.Restart();
                window.DisplayFrame(f);
                if (i >= 0) draw[i] = timer.Elapsed.TotalMilliseconds;
                if (stream.Position != data.Length) throw new Exception("Incomplete decode");
            }
            Console.WriteLine("{0}: decode {1:F3} ms, WPF write {2:F3} ms (median, 81 samples)",
                name, Median(decode), Median(draw));
        }

        static void CompareModes()
        {
            // Use a fixed input, without reading any actual user desktop.
            var source = new BitmapImage(new Uri(Path.GetFullPath("docs/home.png")));
            foreach (int bpp in new [] { 4, 2, 1 })
            {
                var image = new FormatConvertedBitmap(source, bpp == 1 ? PixelFormats.Indexed8 :
                    bpp == 2 ? PixelFormats.Bgr565 : PixelFormats.Bgr32, bpp == 1 ? Bgr233.Palette() : null, 0);
                int width = image.PixelWidth, height = image.PixelHeight;
                var original = new byte[width * height * bpp];
                image.CopyPixels(original, width * bpp, 0);
                var start = new ProcessStartInfo
                {
                    FileName = Environment.GetEnvironmentVariable("MACVNC_TEST_NODE"),
                    Arguments = "tests/compress-fixture.cjs",
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true
                };
                byte[] packet;
                using (var peer = Process.Start(start))
                using (var payload = new MemoryStream())
                {
                    peer.StandardInput.BaseStream.Write(original, 0, original.Length);
                    peer.StandardInput.Close();
                    peer.StandardOutput.BaseStream.CopyTo(payload);
                    if (!peer.WaitForExit(5000) || peer.ExitCode != 0) throw new Exception("Fixture generation failed");
                    packet = payload.ToArray();
                }

                var samples = new double[31];
                for (int i = -3; i < samples.Length; ++i)
                using (var frame = new Framebuffer(width,height,bpp))
                {
                    var input = new Wire(new MemoryStream(packet),65536);
                    var timer = Stopwatch.StartNew();
                    frame.Decode(input,6,0,0,width,height);
                    if (i >= 0) samples[i] = timer.Elapsed.TotalMilliseconds;
                    if (i == 0)
                        for (int j=0; j<original.Length; ++j)
                            if (original[j] != frame.Pixels[j]) throw new Exception("Zlib replay mismatch");
                }
                Console.WriteLine("Sample {0}x{1}, {2} bpp: Raw {3} bytes, Zlib {4} bytes, Zlib decode {5:F3} ms (median, 31 samples)",
                    width,height,bpp*8,original.Length,packet.Length,Median(samples));
            }
        }

        static void Send(Stream stream, params byte[] data) { stream.Write(data, 0, data.Length); }

        static void Handshake(Stream stream, Wire wire, int width, int height)
        {
            Send(stream,Encoding.ASCII.GetBytes("RFB 003.008\n"));
            wire.Take(12);
            Send(stream,1,2);
            wire.Take(1);
            Send(stream,new byte[16]);
            wire.Take(16);
            Send(stream,0,0,0,0);
            wire.Take(1);
            Send(stream,(byte)(width>>8),(byte)width,(byte)(height>>8),(byte)height);
            Send(stream,new byte[20]);
            wire.Take(20);
            wire.Take(2);
            wire.Take(wire.U16() * 4);
            wire.Take(10);
        }

        // Measure when a real TCP peer receives the next request relative to sending the first header.
        static void Timing()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                using (var client = new RfbClient(DisplayMode.Balanced))
                using (var password = new SecureString())
                using (var complete = new AutoResetEvent(false))
                {
                    foreach (char c in "testonly") password.AppendChar(c);
                    client.Updated += () =>
                    {
                        Thread.Sleep(8);
                        client.Frames.TryPresent(f => true);
                        complete.Set();
                    };
                    client.Start(Device.Parse("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port.ToString(), "", false),
                        new VncLogin(password));
                    var accept = listener.BeginAcceptTcpClient(null,null);
                    if (!accept.AsyncWaitHandle.WaitOne(5000)) throw new TimeoutException("Loopback connect");
                    using (var socket = listener.EndAcceptTcpClient(accept))
                    {
                        socket.NoDelay = true;
                        socket.ReceiveTimeout = 3000;
                        var stream = socket.GetStream();
                        var wire = new Wire(stream);
                        Handshake(stream, wire, 256, 256);
                        byte[] header = { 0,0,0,1, 0,0,0,0, 1,0,1,0, 0,0,0,0 };
                        byte[] pixels = new byte[256*256*4];
                        var samples = new double[31];
                        var timer = Stopwatch.StartNew();
                        for (int i = -3; i < samples.Length; i++)
                        {
                            timer.Restart();
                            Send(stream,header);
                            // Hold the payload for 12 ms to represent transfer time. Observe the next
                            // request on the same socket without delaying an early measurement.
                            bool early = socket.Client.Poll(12000, SelectMode.SelectRead);
                            if (early) wire.Take(10);
                            double at = timer.Elapsed.TotalMilliseconds;
                            if (early && at < 12) Thread.Sleep((int)(12-at));
                            Send(stream,pixels);
                            if (!early) { wire.Take(10); at = timer.Elapsed.TotalMilliseconds; }
                            if (!complete.WaitOne(3000)) throw new TimeoutException("Loopback frame");
                            if (i >= 0) samples[i] = at;
                        }
                        Console.WriteLine("Header to next request: {0:F3} ms (median, 31 samples, 12 ms payload hold, 8 ms consumer delay)", Median(samples));
                    }
                }
            }
            finally { listener.Stop(); }
        }
    }
}
