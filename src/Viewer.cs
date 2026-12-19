using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.Windows.Threading;
using System.Diagnostics;

namespace MacVNC
{
    internal sealed partial class Shell
    {
        readonly Dictionary<Key, uint> down = new Dictionary<Key, uint>();
        bool fullscreen, actualPixels;
        WindowState restoreState;
        Image screen;
        ScrollViewer viewport;
        WriteableBitmap bitmap;
        CheckBox watch, command;
        byte buttons;
        int lastX, lastY;
        readonly DispatcherTimer statsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        readonly Stopwatch statsClock = new Stopwatch();
        long lastBytes, lastUpdates;
        int presented;

        void InitViewer()
        {
            statsTimer.Tick += delegate { UpdateStats(); };
            screen = Get<Image>("Screen");
            viewport = Get<ScrollViewer>("Viewport");
            watch = Get<CheckBox>("Watch");
            command = Get<CheckBox>("Command");
            watch.Click += delegate { ReleaseInput(); screen.Focus(); };
            command.Click += delegate { ReleaseInput(); screen.Focus(); };
            On("Disconnect", () => EndSession(""));
            On("Scale", () => { actualPixels = !actualPixels; StretchScreen(); screen.Focus(); });
            On("Full", Fullscreen);
            Deactivated += delegate { ReleaseInput(); };
            DpiChanged += delegate
            {
                if (actualPixels && bitmap != null) Dispatcher.BeginInvoke(new Action(StretchScreen));
            };
            screen.LostKeyboardFocus += delegate { ReleaseInput(); };
            screen.LostMouseCapture += delegate { if (buttons != 0) ReleaseInput(); };
            screen.MouseDown += MouseButtonChanged;
            screen.MouseUp += MouseButtonChanged;
            screen.MouseMove += delegate(object sender, MouseEventArgs e)
            {
                if (!CanControl || !IsActive || !screen.IsKeyboardFocused) return;
                int x = lastX, y = lastY;
                Locate(e);
                if (x != lastX || y != lastY) session.Pointer(lastX, lastY, buttons, true);
            };
            screen.PreviewMouseWheel += delegate(object sender, MouseWheelEventArgs e)
            {
                if (!CanControl) return;
                screen.Focus();
                Locate(e);
                for (int i = 0; i < Math.Min(10, Math.Max(1, Math.Abs(e.Delta) / 120)); i++)
                {
                    session.Pointer(lastX, lastY, (byte)(buttons | (e.Delta > 0 ? 8 : 16)));
                    session.Pointer(lastX, lastY, buttons);
                }
                e.Handled = true;
            };
            PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (page != "Viewer" || e.Key != Key.F11) return;
                if (!e.IsRepeat) Fullscreen();
                e.Handled = true;
            };
            screen.PreviewKeyDown += HandleKey;
            screen.PreviewKeyUp += HandleKey;
        }

        public void StartViewer(Device d)
        {
            LabelText("Remote", d.Address);
            watch.IsChecked = d.ReadOnly;
            actualPixels = false;
            presented = 0;
            lastBytes = session == null ? 0 : session.ReceivedBytes;
            lastUpdates = session == null ? 0 : session.DecodedUpdates;
            statsClock.Restart();
            if (session != null) statsTimer.Start();
            Page("Viewer");
            StretchScreen();
            screen.Focus();
        }

        void UpdateStats()
        {
            if (session == null || bitmap == null) return;
            double seconds = Math.Max(0.001, statsClock.Elapsed.TotalSeconds);
            long received = session.ReceivedBytes, updates = session.DecodedUpdates;
            double speed = (received - lastBytes) / seconds / 1048576;
            string rate = speed < 1 ? (speed * 1024).ToString("0") + " KiB/s" : speed.ToString("0.0") + " MiB/s";
            string format = session.Mode == DisplayMode.Smooth ? "流畅" :
                session.Mode == DisplayMode.Compatible ? "兼容" : "均衡";
            string size = bitmap.PixelWidth + " × " + bitmap.PixelHeight;
            string fps = (presented / seconds).ToString("0") + "/" + FrameClock.Rate + " FPS";
            LabelText("Resolution", size + "  ·  " + fps + "  ·  " + rate);
            Get<TextBlock>("Resolution").ToolTip = format + "  ·  " + session.LastEncoding + "  ·  " +
                (session.Continuous ? "连续推送" : "增量请求") +
                "\n解码 " + ((updates - lastUpdates) / seconds).ToString("0.0") + " 次/秒  ·  接收 " + rate +
                "\n界面提交 " + (presented / seconds).ToString("0.0") + " FPS  ·  目标 " + FrameClock.Rate +
                " FPS\n仅统计有更新的画面，静止时可降至 0。";
            lastUpdates = updates;
            lastBytes = received;
            presented = 0;
            statsClock.Restart();
        }

        public void DisplayFrame(Framebuffer f)
        {
            if (!TryDisplayFrame(f)) throw new InvalidOperationException("Bitmap busy");
        }

        internal bool TryDisplayFrame(Framebuffer f)
        {
            var format = f.Bpp == 2 ? PixelFormats.Bgr565 : PixelFormats.Bgr32;
            if (bitmap == null || bitmap.PixelWidth != f.Width || bitmap.PixelHeight != f.Height || bitmap.Format != format)
            {
                bitmap = new WriteableBitmap(f.Width, f.Height, 96, 96, format, null);
                screen.Source = bitmap;
                LabelText("Resolution", f.Width + " × " + f.Height + "  ·  目标 " + FrameClock.Rate + " FPS");
                StretchScreen();
            }
            if (!bitmap.TryLock(new Duration(TimeSpan.Zero))) return false;
            try
            {
                for (int i = 0; i < f.Changes.Count; ++i)
                {
                    var region = f.Changes[i];
                    bitmap.WritePixels(region, f.Pixels, f.Width * f.Bpp, region.X, region.Y);
                }
                presented++;
                return true;
            }
            finally { bitmap.Unlock(); }
        }

        void StretchScreen()
        {
            viewport.HorizontalScrollBarVisibility = viewport.VerticalScrollBarVisibility =
                actualPixels ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            var source = PresentationSource.FromVisual(screen);
            var dpi = source == null ? Matrix.Identity : source.CompositionTarget.TransformToDevice;
            screen.Width = actualPixels && bitmap != null ? bitmap.PixelWidth / dpi.M11 : double.NaN;
            screen.Height = actualPixels && bitmap != null ? bitmap.PixelHeight / dpi.M22 : double.NaN;
            Get<Button>("Scale").Content = actualPixels ? "适应窗口" : "原始大小";
        }

        void Fullscreen()
        {
            ReleaseInput();
            fullscreen = !fullscreen;
            if (fullscreen)
            {
                restoreState = WindowState;
                WindowState = WindowState.Normal;
                ResizeMode = ResizeMode.NoResize;
                WindowState = WindowState.Maximized;
            }
            else
            {
                WindowState = WindowState.Normal;
                ResizeMode = ResizeMode.CanResize;
                WindowState = restoreState;
            }
            ShowPart("WindowTools", !fullscreen);
            screen.Focus();
        }

        void StopViewer()
        {
            statsTimer.Stop();
            statsClock.Reset();
            Get<TextBlock>("Resolution").ToolTip = null;
            ReleaseInput();
            if (fullscreen) Fullscreen();
            screen.Source = null;
            bitmap = null;
        }

        bool CanControl { get { return session != null && bitmap != null && page == "Viewer" && watch.IsChecked != true; } }

        void Locate(MouseEventArgs e)
        {
            var point = e.GetPosition(screen);
            lastX = Coordinate(point.X, screen.ActualWidth, bitmap.PixelWidth);
            lastY = Coordinate(point.Y, screen.ActualHeight, bitmap.PixelHeight);
        }

        public static int Coordinate(double position, double extent, int pixels)
        {
            return Math.Max(0, Math.Min(pixels - 1, (int)(position * pixels / Math.Max(1, extent))));
        }

        void MouseButtonChanged(object sender, MouseButtonEventArgs e)
        {
            screen.Focus();
            if (!CanControl) return;
            int bit = e.ChangedButton == MouseButton.Left ? 1 : e.ChangedButton == MouseButton.Middle ? 2 :
                e.ChangedButton == MouseButton.Right ? 4 : 0;
            if (bit == 0) return;
            Locate(e);
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                screen.CaptureMouse();
                buttons |= (byte)bit;
            }
            else buttons &= (byte)~bit;
            session.Pointer(lastX, lastY, buttons);
            if (buttons == 0) screen.ReleaseMouseCapture();
            e.Handled = true;
        }

        void ReleaseInput()
        {
            if (session != null)
            {
                foreach (uint symbol in down.Values) session.Key(symbol, false);
                if (buttons != 0) session.Pointer(lastX, lastY, 0);
            }
            down.Clear();
            buttons = 0;
            if (screen.IsMouseCaptured) screen.ReleaseMouseCapture();
        }

        void HandleKey(object sender, KeyEventArgs e)
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.F4 && (Keyboard.Modifiers & ModifierKeys.Alt) != 0) return;
            e.Handled = ForwardKey(key, e.IsDown, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
        }

        internal bool ForwardKey(Key key, bool pressed, bool shift)
        {
            if (!CanControl || key == Key.F11 || key == Key.LWin || key == Key.RWin) return false;
            uint symbol;
            if (pressed)
            {
                if (!down.TryGetValue(key, out symbol))
                {
                    symbol = KeySymbol(key, shift, command.IsChecked == true);
                    if (symbol == 0) return false;
                    down.Add(key, symbol);
                }
                session.Key(symbol, true);
            }
            else if (down.TryGetValue(key, out symbol))
            {
                session.Key(symbol, false);
                down.Remove(key);
            }
            return true;
        }

        // Standard US physical keys. Apple Screen Sharing maps Super to Command and Meta to Option.
        public static uint KeySymbol(Key key, bool shift, bool ctrlAsCommand)
        {
            if (key >= Key.A && key <= Key.Z) return (uint)((shift ? 'A' : 'a') + (key - Key.A));
            if (key >= Key.D0 && key <= Key.D9) return (shift ? ")!@#$%^&*(" : "0123456789")[key - Key.D0];
            if (key >= Key.NumPad0 && key <= Key.NumPad9) return (uint)('0' + (key - Key.NumPad0));
            if (key >= Key.F1 && key <= Key.F20) return (uint)(0xffbe + (key - Key.F1));
            switch (key)
            {
                case Key.Return: return 0xff0d;
                case Key.Space: return 32;
                case Key.Back: return 0xff08;
                case Key.Tab: return 0xff09;
                case Key.Escape: return 0xff1b;
                case Key.Left: return 0xff51;
                case Key.Up: return 0xff52;
                case Key.Right: return 0xff53;
                case Key.Down: return 0xff54;
                case Key.Insert: return 0xff63;
                case Key.Delete: return 0xffff;
                case Key.Home: return 0xff50;
                case Key.End: return 0xff57;
                case Key.PageUp: return 0xff55;
                case Key.PageDown: return 0xff56;
                case Key.CapsLock: return 0xffe5;
                case Key.LeftCtrl: return ctrlAsCommand ? 0xffebu : 0xffe3u;
                case Key.RightCtrl: return 0xffe4;
                case Key.LeftShift: return 0xffe1;
                case Key.RightShift: return 0xffe2;
                case Key.LeftAlt: return 0xffe7;
                case Key.RightAlt: return 0xffe8;
                case Key.OemMinus: return shift ? '_' : '-';
                case Key.OemPlus: return shift ? '+' : '=';
                case Key.OemOpenBrackets: return shift ? '{' : '[';
                case Key.OemCloseBrackets: return shift ? '}' : ']';
                case Key.OemSemicolon: return shift ? ':' : ';';
                case Key.OemQuotes: return shift ? '"' : '\'';
                case Key.OemPipe: return shift ? '|' : '\\';
                case Key.OemComma: return shift ? '<' : ',';
                case Key.OemPeriod: return shift ? '>' : '.';
                case Key.OemQuestion: return shift ? '?' : '/';
                case Key.OemTilde: return shift ? '~' : '\x60';
                case Key.Add: return '+';
                case Key.Subtract: return '-';
                case Key.Multiply: return '*';
                case Key.Divide: return '/';
                case Key.Decimal: return '.';
                default: return 0;
            }
        }
    }
}
