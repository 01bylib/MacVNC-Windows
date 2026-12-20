using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MacVNC
{
    internal static partial class Smoke
    {
        static void Reject<T>(Action action, string name) where T : Exception
        {
            try { action(); }
            catch (T) { Check(true, name); return; }
            throw new Exception("Expected rejection " + name);
        }

        static void ProtocolTests()
        {
            Reject<ArgumentException>(() => Device.Parse("vnc://oops", "5900", "", false), "Reject URLs");
            Reject<ArgumentException>(() => Device.Parse("mac.local", "65536", "", false), "Port limit");
            Check(Device.Parse("[::1]", "5900", "", true).Address == "[::1]:5900", "IPv6 address");
            var saved = new AddressBook(data);
            var entry = saved.Items[0];
            var second = new AddressBook(data);
            saved.Update(entry, Device.Parse(entry.Host, "5901", "Renamed", true));
            Check(new AddressBook(data).Items[0].Name == "Renamed", "Rename saved target");
            var other = Device.Parse("studio.local","5900","Second window",false);
            second.Update(null, other);
            saved.Refresh();
            Check(saved.Items.Count == 2 && saved.Items[1].Name == "Renamed", "Merge edits across windows");
            Reject<ArgumentException>(() => second.Update(entry, null), "Reject stale overwrite");
            saved.Update(saved.Items[1], null);
            second.Update(other, null);
            Check(new AddressBook(data).Items.Count == 0, "Remove saved target");
            Check(Shell.KeySymbol(Key.LeftCtrl,false,true) == 0xffeb &&
                Shell.KeySymbol(Key.LeftCtrl,false,false) == 0xffe3 &&
                Shell.KeySymbol(Key.RightCtrl,false,true) == 0xffe4 &&
                Shell.KeySymbol(Key.LeftAlt,false,true) == 0xffe7, "Mac modifiers");
            Check(Shell.KeySymbol(Key.D2,true,false) == '@' && Shell.KeySymbol(Key.A,false,false) == 'a',
                "US layout text");
            Check(Shell.Coordinate(500,1000,2880) == 1440 && Shell.Coordinate(5000,1000,2880) == 2879 &&
                Shell.Coordinate(-1,100,200) == 0, "Scaled pointer and edges");

            var fb = new Framebuffer(20,10);
            Reject<InvalidDataException>(() => fb.Resize(8192,8192), "Frame allocation cap");
            Reject<InvalidDataException>(() => fb.Decode(null,0,19,5,2,1), "Rectangle bounds");
            Reject<InvalidDataException>(() => fb.Decode(null,8,0,0,1,1), "Unadvertised encoding");
            var tiles = new MemoryStream(new byte[]{ 14, 1,2,3,0, 7,8,9,0, 1,0x11,0x12,
                24, 1, 17,18,19,0, 0x11,0x10 });
            fb.Decode(new Wire(tiles),5,0,0,20,10);
            Check(fb.Pixels[0] == 1 && fb.Pixels[84] == 7 && fb.Pixels[148] == 17 &&
                fb.Pixels[64] == 1 && tiles.Position == tiles.Length, "Hextile mixed subrectangles");
            Reject<InvalidDataException>(() => new Framebuffer(2,2).Decode(new Wire(new MemoryStream(
                new byte[]{8,1,0x22,0})), 5,0,0,2,2), "Tile bounds");
            fb.Decode(new Wire(new MemoryStream(new byte[]{0,0,0,0})),1,0,1,20,9);
            Check(fb.Pixels[84] == 1 && fb.Pixels[164] == 7, "Overlapping CopyRect");
            Reject<EndOfStreamException>(() => new Wire(new MemoryStream(new byte[2])).Take(3), "Truncated input");


            shell.Get<TextBox>("Host").Text = "127.0.0.1";
            Check(shell.Get<ComboBox>("Quality").SelectedIndex == 1, "Smooth mode selected by default");
            TestMacLogin();
            Click("SwitchLogin");
            shell.Get<PasswordBox>("Secret").Password = "overlimit";
            Click("Connect");
            Check(shell.Get<TextBlock>("Error").Text.Length > 0, "No silent password truncation");
            Exchange("003.889","ok");
            Exchange("003.008","denied");
            Exchange("003.007","noauth");
            Exchange("003.003","cancel");
            TestWriter();
            DeliveryTests();
        }

        static void Send(Stream stream, params byte[] bytes) { stream.Write(bytes,0,bytes.Length); }
        static void Expect(Wire wire, byte[] bytes, string name)
        {
            Check(BitConverter.ToString(wire.Take(bytes.Length)) == BitConverter.ToString(bytes), name);
        }

        static void Hello(Stream stream, Wire wire, string version, string mode)
        {
            Send(stream,Encoding.ASCII.GetBytes("RFB "));
            Send(stream,Encoding.ASCII.GetBytes(version + "\n"));
            bool legacy = version == "003.889" || version == "003.003";
            string expected = legacy ? "003.003" : version;
            Expect(wire,Encoding.ASCII.GetBytes("RFB " + expected + "\n"), "Negotiation " + version);
            if (mode == "noauth") { Send(stream,1,1); return; }
            if (legacy) Send(stream,0,0,0,2);
            else
            {
                Send(stream,3,1,2,30);
                Check(wire.Byte() == 2, "Selected password type");
            }
            Send(stream,0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15);
            // Reference response from an independent crypto provider for the fixed test fixture.
            Expect(wire,new byte[]{0xb8,0x66,0x92,0x41,0x25,0xc8,0xee,0xbb,
                0x9d,0xeb,0xc1,0xdb,0x61,0xc5,0x38,0xe2}, "VNC authentication fixture");
            if (mode == "denied") { Send(stream,0,0,0,1,0,0,0,0); return; }
            Send(stream,0,0,0,0);
            Check(wire.Byte() == 1, "Share existing session");
            Send(stream,0,3,0,2);
            Send(stream,new byte[16]);
            Send(stream,0,0,0,3,77,97,99);
            var fmt = wire.Take(20);
            if (mode == "economy")
                Check(fmt[4] == 8 && fmt[5] == 8 && fmt[7] == 1 && fmt[9] == 7 && fmt[11] == 7 &&
                    fmt[13] == 3 && fmt[14] == 0 && fmt[15] == 3 && fmt[16] == 6, "BGR233 true color negotiated");
            else if (mode == "smooth")
                Check(fmt[4] == 16 && fmt[5] == 16 && fmt[6] == 0 && fmt[9] == 31 && fmt[11] == 63 &&
                    fmt[13] == 31 && fmt[14] == 11 && fmt[15] == 5, "RGB565 negotiated");
            else Check(fmt[0] == 0 && fmt[4] == 32 && fmt[6] == 0 && fmt[7] == 1 && fmt[14] == 16,
                "Requested BGR32");
            var enc = wire.Take(mode == "compatible" ? 20 : 40);
            if (mode == "compatible")
                Check(enc[3] == 4 && enc[11] == 5 && enc[19] == 33, "Legacy encoding list");
            else Check(enc[0] == 2 && enc[3] == 9 && enc[7] == 1 && enc[11] == 16 && enc[15] == 6 &&
                enc[27] == 33 && enc[31] == 17 && enc[35] == 1 &&
                enc[36] == 255 && enc[37] == 255 && enc[38] == 254 && enc[39] == 199,
                "ZRLE prioritized over Zlib with Cursor, CompressionLevel 1, DesktopSize and ContinuousUpdates");
            Expect(wire,new byte[]{3,0,0,0,0,0,0,3,0,2}, "Initial frame request");
            if (mode == "continuous")
            {
                Send(stream,150);
                Expect(wire,new byte[]{150,1,0,0,0,0,0,3,0,2}, "Enable push on server confirmation");
            }
            Send(stream, 2, 3,0,0,0,0,0,0,2,65,66); // Bell and unsolicited clipboard
            if (mode == "economy")
            {
                Send(stream, 0,0,0,1, 0,0,0,0,0,3,0,2, 0,0,0,6);
                Expect(wire,new byte[]{3,1,0,0,0,0,0,3,0,2}, "Economy prefetch before payload");
                Send(stream,Packet("eJxitzjA8N8eAAAA//8="));
                return;
            }
            if (mode == "smooth")
            {
                Send(stream, 0,0,0,1, 0,0,0,0,0,3,0,2, 0,0,0,6);
                Expect(wire,new byte[]{3,1,0,0,0,0,0,3,0,2}, "Next request received before pixel payload");
                Send(stream, Packet("eJxi+PGAXZ6BgeH/////AQAAAP//"));
                return;
            }
            Send(stream, 0,0,0,1, 0,0,0,0,0,3,0,2, 0,0,0,0);
            Send(stream, 1,2,3,0, 4,5,6,0, 7,8,9,0, 10,11,12,0, 13,14,15,0, 16,17,18,0);
        }

        static void PumpUntil(Func<bool> predicate)
        {
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            while (!predicate())
            {
                if (elapsed.ElapsedMilliseconds > 6500) throw new TimeoutException("UI test");
                var frame = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,
                    new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
                Thread.Sleep(4);
            }
        }

        static void Exchange(string version, string mode)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                var accept = listener.BeginAcceptTcpClient(null,null);
                shell.Get<ComboBox>("Quality").SelectedIndex = 0;
                shell.Get<TextBox>("Port").Text = ((IPEndPoint)listener.LocalEndpoint).Port.ToString();
                shell.Get<PasswordBox>("Secret").Password = "password";
                shell.Get<CheckBox>("Remember").IsChecked = true;
                shell.Get<CheckBox>("ReadOnly").IsChecked = true;
                Click("Connect");
                Check(shell.Get<PasswordBox>("Secret").Password == "" && shell.Get<StackPanel>("Pending").Visibility
                    == Visibility.Visible, "Pending, cleared secret");
                PumpUntil(() => accept.IsCompleted);
                using (var peer = listener.EndAcceptTcpClient(accept))
                {
                    peer.ReceiveTimeout = 5000;
                    var stream = peer.GetStream();
                    var wire = new Wire(stream);
                    if (mode == "cancel")
                    {
                        Click("Stop");
                        Check(stream.ReadByte() == -1, "Cancel interrupts read");
                    }
                    else Hello(stream,wire,version,mode);
                    if (mode == "ok")
                    {
                        PumpUntil(() => shell.Get<Image>("Screen").Source != null);
                        var image = (BitmapSource)shell.Get<Image>("Screen").Source;
                        byte[] bytes = new byte[24];
                        image.CopyPixels(bytes,12,0);
                        Check(bytes[0] == 1 && bytes[22] == 18 && image.PixelWidth == 3, "WPF first frame");
                        Check(shell.Get<CheckBox>("Watch").IsChecked == true, "View-only retained");
                        Check(!File.ReadAllText(data).Contains("password") && new AddressBook(data).Items.Count == 1,
                            "Only endpoint persisted on success");
                        Expect(wire,new byte[]{3,1,0,0,0,0,0,3,0,2}, "Incremental request");
                        Check(!shell.ForwardKey(Key.A, true, false), "View-only rejects key events");
                        Check(!shell.ForwardWheel(120), "View-only rejects wheel events");
                        var watch = shell.Get<CheckBox>("Watch");
                        watch.IsChecked = false;
                        watch.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                        var detent = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, 120)
                        {
                            RoutedEvent = Mouse.PreviewMouseWheelEvent
                        };
                        shell.Get<Image>("Screen").RaiseEvent(detent);
                        Check(detent.Handled, "Viewer forwards wheel event before the local scroll viewer");
                        for (int i = 0; i < 4; i++)
                            Expect(wire, new byte[]{5,8,0,0,0,0,5,0,0,0,0,0}, "Default wheel up pair " + (i+1));
                        Click("WheelSpeed");
                        Check(shell.ForwardWheel(-60), "Change to six steps per detent while connected");
                        for (int i = 0; i < 3; i++)
                            Expect(wire, new byte[]{5,16,0,0,0,0,5,0,0,0,0,0}, "Half detent wheel down pair " + (i+1));
                        for (int i = 0; i < 4; i++) Click("WheelSpeed");
                        Check(shell.ForwardKey(Key.LeftCtrl, true, false), "Control mode forwards key events");
                        watch.IsChecked = true;
                        watch.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                        Expect(wire,new byte[]{4,1,0,0,0,0,255,235, 4,0,0,0,0,0,255,235},
                            "Re-entering view-only releases held Command");
                        Send(stream,0,0,0,1, 0,1,0,1,0,1,0,1, 0,0,0,0, 42,43,44,0);
                        PumpUntil(() => { image.CopyPixels(bytes,12,0); return bytes[16] == 42; });
                        Check(bytes[0] == 1 && bytes[20] == 16, "Partial update preserves adjacent pixels");
                        wire.Take(10);
                        Send(stream,0,0,0,1, 0,0,0,0,0,5,0,4, 255,255,255,33);
                        Expect(wire,new byte[]{3,0,0,0,0,0,0,5,0,4}, "DesktopSize and full refresh");
                        Send(stream, 0,0,0,1, 0,0,0,0,0,5,0,4, 0,0,0,0);
                        Send(stream, new byte[80]);
                        wire.Take(10);
                        PumpUntil(() => ((BitmapSource)shell.Get<Image>("Screen").Source).PixelWidth == 5);
                    }
                }
                PumpUntil(() => shell.Get<StackPanel>("Form").Visibility == Visibility.Visible);
                string error = shell.Get<TextBlock>("Error").Text;
                Check(error.Contains(mode == "denied" ? "验证失败" : mode == "noauth" ? "显示程序" :
                    mode == "ok" ? "连接" : "") && shell.Get<Image>("Screen").Source == null, "Return to form " + mode);
                Check(new AddressBook(data).Items.Count == 1, "No unintended persistence");
            }
            finally { listener.Stop(); }
        }

        static void TestWriter()
        {
            var listener = new TcpListener(IPAddress.Loopback,0);
            listener.Start();
            try
            {
                var accept = listener.BeginAcceptTcpClient(null,null);
                using (var client = new RfbClient(DisplayMode.Balanced))
                using (var pass = new SecureString())
                {
                    foreach (var c in "password") pass.AppendChar(c);
                    var login = new VncLogin(pass);
                    client.Updated += delegate
                    {
                        client.Key(0xffeb, true);
                        client.Pointer(1,1,1);
                        client.Pointer(1,1,0);
                        client.Key(0xffeb, false);
                    };
                    client.Start(Device.Parse("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port.ToString(),"",false),login);
                    PumpUntil(() => accept.IsCompleted);
                    using (var peer = listener.EndAcceptTcpClient(accept))
                    {
                        peer.ReceiveTimeout = 4000;
                        var stream = peer.GetStream();
                        var wire = new Wire(stream);
                        Hello(stream,wire,"003.008","ok");
                        Expect(wire,new byte[]{3,1,0,0,0,0,0,3,0,2}, "Prefetch before display callback");
                        Expect(wire,new byte[]{4,1,0,0,0,0,255,235, 5,1,0,1,0,1, 5,0,0,1,0,1, 4,0,0,0,0,0,255,235},
                            "Ordered mouse and keyboard packets");
                    }
                }
            }
            finally { listener.Stop(); }
        }
    }
}
