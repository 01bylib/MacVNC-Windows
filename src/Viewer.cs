using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Diagnostics;

namespace MacVNC
{
    internal static class Bgr233
    {
        public static Color ColorAt(int pixel)
        {
            return Color.FromRgb((byte)((pixel & 7) * 255 / 7),
                (byte)(((pixel >> 3) & 7) * 255 / 7), (byte)((pixel >> 6) * 85));
        }

        public static BitmapPalette Palette()
        {
            var colors = new Color[256];
            for (int i = 0; i < colors.Length; i++) colors[i] = ColorAt(i);
            return new BitmapPalette(colors);
        }
    }

    internal sealed partial class Shell
    {
        readonly Dictionary<Key, uint> down = new Dictionary<Key, uint>();
        bool fullscreen, actualPixels, sharpScaling = true;
        WindowState restoreState;
        Image screen;
        ScrollViewer viewport;
        WriteableBitmap bitmap;
        CheckBox watch, command, clipboardSync;
        byte buttons;
        int lastX, lastY, pressX, pressY;
        bool draggingWindow;
        long dragStart, dragBytes, dragUpdates, dragReceive, dragWait, dragPrevious, dragLongest;
        int dragPresented;
        string lastDrag;
        readonly PointerThrottle pointerThrottle = new PointerThrottle(Stopwatch.Frequency, 12);
        DispatcherTimer moveFlushTimer;
        Cursor remoteCursor;
        bool ownsRemoteCursor;
        HwndSource hwndSource;
        bool clipboardListening;
        string lastRemoteClipboard;
        readonly DispatcherTimer statsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        readonly Stopwatch statsClock = new Stopwatch();
        long lastBytes, lastUpdates;
        int presented;
        readonly WheelInput wheel = new WheelInput();
        readonly WheelInput hwheel = new WheelInput();

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool AddClipboardFormatListener(IntPtr hwnd);

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

        void InitViewer()
        {
            statsTimer.Tick += delegate { UpdateStats(); };
            moveFlushTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher);
            moveFlushTimer.Tick += delegate
            {
                moveFlushTimer.Stop();
                FlushPendingMove(true);
            };
            screen = Get<Image>("Screen");
            viewport = Get<ScrollViewer>("Viewport");
            watch = Get<CheckBox>("Watch");
            command = Get<CheckBox>("Command");
            clipboardSync = Get<CheckBox>("ClipboardSync");
            watch.Click += delegate { ReleaseInput(); UpdateScreenCursor(); UpdateControlButtons(); screen.Focus(); };
            command.Click += delegate { ReleaseInput(); screen.Focus(); };
            clipboardSync.Click += delegate
            {
                bool enabled = clipboardSync.IsChecked == true;
                if (session != null) session.ClipboardEnabled = enabled;
                if (enabled && CanControl) PushLocalClipboard(true);
                screen.Focus();
            };
            On("Shortcuts", () => { if (CanControl) Get<Popup>("ShortcutPopup").IsOpen = !Get<Popup>("ShortcutPopup").IsOpen; });
            On("ShortcutSpotlight", () => SendShortcut(0xffeb, 32));
            On("ShortcutSwitchApp", () => SendShortcut(0xffeb, 0xff09));
            On("ShortcutCloseWindow", () => SendShortcut(0xffeb, 'w'));
            On("ShortcutQuitApp", () => SendShortcut(0xffeb, 'q'));
            On("ShortcutScreenshot", () => SendShortcut(0xffeb, 0xffe1, '4'));
            On("ShortcutLock", () => SendShortcut(0xffe3, 0xffeb, 'q'));
            On("ShortcutForceQuit", () => SendShortcut(0xffe7, 0xffeb, 0xff1b));
            On("ModeSwitch", () => { if (session != null && activeAuth != null) Get<Popup>("ModePopup").IsOpen = !Get<Popup>("ModePopup").IsOpen; });
            On("ModeSmooth", () => SwitchMode(DisplayMode.Smooth));
            On("ModeBalanced", () => SwitchMode(DisplayMode.Balanced));
            On("ModeEconomy", () => SwitchMode(DisplayMode.Economy));
            On("ModeCompatible", () => SwitchMode(DisplayMode.Compatible));
            On("SharpScale", () =>
            {
                sharpScaling = !sharpScaling;
                RenderOptions.SetBitmapScalingMode(screen, sharpScaling ? BitmapScalingMode.HighQuality : BitmapScalingMode.LowQuality);
                Get<Button>("SharpScale").Content = sharpScaling ? "清晰" : "平滑";
                screen.Focus();
            });
            SourceInitialized += delegate
            {
                hwndSource = PresentationSource.FromVisual(this) as HwndSource;
                if (hwndSource != null)
                {
                    hwndSource.AddHook(WindowHook);
                    clipboardListening = AddClipboardFormatListener(hwndSource.Handle);
                }
            };
            On("Disconnect", () => EndSession(""));
            On("WheelSpeed", () =>
            {
                wheel.Cycle();
                hwheel.Cycle();
                Get<Button>("WheelSpeed").Content = "滚轮 " + wheel.Speed + "×";
                screen.Focus();
            });
            StateChanged += delegate
            {
                if (pacer == null) return;
                pacer.SetPaused(WindowState == WindowState.Minimized);
                ResetStats();
            };
            On("Scale", () => { actualPixels = !actualPixels; StretchScreen(); screen.Focus(); });
            On("Refresh", () => { if (session != null) session.RequestFullRefresh(); screen.Focus(); });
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
                if (x == lastX && y == lastY) return;
                if ((buttons & 1) != 0 && !draggingWindow &&
                    Math.Abs(lastX - pressX) + Math.Abs(lastY - pressY) >= 8)
                {
                    BeginDrag();
                }
                // Keep the newest drag coordinates available to a pipelined request.
                // A slow previous pixel transfer must not stall fresh pointer input.
                int intervalMs = buttons == 0 ? 12 : session.LowLatency ? 8 :
                    Math.Max(16, Math.Min(50, session.LastUpdateMs / 2));
                long delay;
                if (pointerThrottle.Move(Stopwatch.GetTimestamp(), lastX, lastY, buttons, out delay, intervalMs))
                {
                    moveFlushTimer.Stop();
                    session.Pointer(lastX, lastY, buttons, true);
                }
                else if (!moveFlushTimer.IsEnabled)
                {
                    moveFlushTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1,
                        Math.Ceiling(delay * 1000.0 / Stopwatch.Frequency)));
                    moveFlushTimer.Start();
                }
            };
            screen.PreviewMouseWheel += delegate(object sender, MouseWheelEventArgs e)
            {
                if (!CanControl) return;
                screen.Focus();
                Locate(e);
                ForwardWheel(e.Delta);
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

        internal bool ForwardWheel(int delta)
        {
            if (!CanControl) return false;
            int steps = wheel.Add(delta);
            if (steps != 0)
            {
                moveFlushTimer.Stop();
                FlushPendingMove(true);
                session.Wheel(lastX, lastY, buttons, steps);
            }
            return true;
        }

        internal bool ForwardHorizontalWheel(int delta)
        {
            if (!CanControl) return false;
            int steps = hwheel.Add(delta);
            if (steps != 0)
            {
                moveFlushTimer.Stop();
                FlushPendingMove(true);
                session.HorizontalWheel(lastX, lastY, buttons, steps);
            }
            return true;
        }

        internal bool SendShortcut(params uint[] symbols)
        {
            Get<Popup>("ShortcutPopup").IsOpen = false;
            if (!CanControl || symbols == null || symbols.Length == 0) return false;
            ReleaseInput();
            session.SendChord(symbols);
            screen.Focus();
            return true;
        }

        void UpdateControlButtons()
        {
            bool writable = watch.IsChecked != true;
            Get<Button>("Shortcuts").IsEnabled = writable;
            if (!writable) Get<Popup>("ShortcutPopup").IsOpen = false;
        }

        void UpdateModeButton(DisplayMode mode)
        {
            Get<Button>("ModeSwitch").Content = ModeLabel(mode) + " ▾";
        }

        void DisposeWindowHooks()
        {
            if (hwndSource == null) return;
            if (clipboardListening)
            {
                RemoveClipboardFormatListener(hwndSource.Handle);
                clipboardListening = false;
            }
            hwndSource.RemoveHook(WindowHook);
            hwndSource = null;
        }

        IntPtr WindowHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_MOUSEHWHEEL = 0x020E;
            const int WM_CLIPBOARDUPDATE = 0x031D;
            if (msg == WM_CLIPBOARDUPDATE)
            {
                if (CanControl && clipboardSync.IsChecked == true) PushLocalClipboard(false);
                return IntPtr.Zero;
            }
            if (msg == WM_MOUSEHWHEEL && CanControl && screen != null && screen.IsMouseOver)
            {
                var pt = Mouse.GetPosition(screen);
                lastX = Coordinate(pt.X, screen.ActualWidth, bitmap.PixelWidth);
                lastY = Coordinate(pt.Y, screen.ActualHeight, bitmap.PixelHeight);
                int delta = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
                if (delta != 0)
                {
                    ForwardHorizontalWheel(delta);
                    handled = true;
                }
            }
            return IntPtr.Zero;
        }

        internal void ApplyRemoteClipboard(string text)
        {
            if (clipboardSync.IsChecked != true || text == null) return;
            string windowsText = text.Replace("\r\n", "\n").Replace("\n", "\r\n");
            lastRemoteClipboard = windowsText;
            try { Clipboard.SetText(windowsText); }
            catch { }
        }

        void PushLocalClipboard(bool force)
        {
            if (session == null || clipboardSync.IsChecked != true || watch.IsChecked == true) return;
            try
            {
                if (!Clipboard.ContainsText()) return;
                string text = Clipboard.GetText();
                if (string.IsNullOrEmpty(text)) return;
                if (!force && text == lastRemoteClipboard) return;
                lastRemoteClipboard = text;
                session.SendClipboard(text);
            }
            catch { }
        }

        void ResetStats()
        {
            presented = 0;
            lastBytes = session == null ? 0 : session.ReceivedBytes;
            lastUpdates = session == null ? 0 : session.DecodedUpdates;
            statsClock.Restart();
            statsTimer.Stop();
            if (session != null && WindowState != WindowState.Minimized) statsTimer.Start();
        }

        public void StartViewer(Device d)
        {
            LabelText("Remote", d.Address);
            watch.IsChecked = d.ReadOnly;
            actualPixels = false;
            ResetStats();
            if (bitmap != null) presented = 1;
            Page("Viewer");
            UpdateScreenCursor();
            UpdateControlButtons();
            UpdateModeButton(session == null ? DisplayMode.Smooth : session.Mode);
            StretchScreen();
            screen.Focus();
        }

        internal void BeginDrag()
        {
            draggingWindow = true;
            dragPrevious = dragStart = Stopwatch.GetTimestamp();
            dragPresented = 0;
            dragLongest = 0;
            dragBytes = session.ReceivedBytes;
            dragUpdates = session.DecodedUpdates;
            dragReceive = session.ReceiveTicks;
            dragWait = session.WaitTicks;
            session.SetDragging(true);
        }

        internal void FinishDrag(bool cleanup)
        {
            draggingWindow = false;
            if (session == null) return;
            session.SetDragging(false, cleanup);
            double seconds = (Stopwatch.GetTimestamp() - dragStart) / (double)Stopwatch.Frequency;
            if (seconds < .5) return;
            double millis = 1000.0 / Stopwatch.Frequency;
            long updates = session.DecodedUpdates - dragUpdates;
            double rate = Math.Max(0, session.ReceivedBytes - dragBytes) / seconds / 1048576;
            double transfer = (session.ReceiveTicks - dragReceive) * millis / Math.Max(1L, updates);
            double wait = (session.WaitTicks - dragWait) * millis / seconds;
            // Only aggregate timing and throughput stay in this window. No input,
            // screen contents, endpoint or credentials are written to a log.
            lastDrag = "\n\n上次拖动 " + seconds.ToString("0.0") + " 秒  ·  " +
                (dragPresented / seconds).ToString("0.0") + " FPS  ·  " + rate.ToString("0.0") + " MiB/s" +
                "\n收到 " + (updates / seconds).ToString("0.0") + " 次更新/秒  ·  接收和解码 " +
                transfer.ToString("0.0") + " ms/次\n等待分块 " + wait.ToString("0") + " ms/秒  ·  最长画面间隔 " +
                (dragPresented == 0 ? "无更新" : (dragLongest * millis).ToString("0") + " ms");
        }

        void UpdateStats()
        {
            if (session == null || bitmap == null) return;
            double seconds = Math.Max(0.001, statsClock.Elapsed.TotalSeconds);
            long received = session.ReceivedBytes, updates = session.DecodedUpdates;
            double speed = (received - lastBytes) / seconds / 1048576;
            string rate = speed < 1 ? (speed * 1024).ToString("0") + " KiB/s" : speed.ToString("0.0") + " MiB/s";
            string format = session.Mode == DisplayMode.Economy ? "省流" :
                session.Mode == DisplayMode.Smooth ? "流畅" :
                session.Mode == DisplayMode.Compatible ? "兼容" : "均衡";
            string size = bitmap.PixelWidth + " × " + bitmap.PixelHeight;
            string fps = "新画面 " + (presented / seconds).ToString("0") + " FPS";
            LabelText("Resolution", fps + "  ·  " + size + "  ·  " + rate);
            Get<TextBlock>("Resolution").ToolTip = size + "  ·  " + format + "  ·  " + session.LastEncoding + "  ·  " +
                (session.Continuous ? "连续推送" : "增量请求") +
                (session.HasRemoteCursor ? "  ·  本地光标" : "") +
                "\n解码 " + ((updates - lastUpdates) / seconds).ToString("0.0") + " 次/秒  ·  单次约 " +
                session.LastUpdateMs + " ms  ·  接收 " + rate +
                "\n新画面 " + (presented / seconds).ToString("0.0") +
                " FPS  ·  仅统计写入窗口的画面更新，静止时可降至 0。" +
                "\n标准 VNC 的更新速度取决于 Mac、网络和本机处理速度。" + lastDrag;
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
            var format = f.Bpp == 1 ? PixelFormats.Indexed8 : f.Bpp == 2 ? PixelFormats.Bgr565 : PixelFormats.Bgr32;
            if (bitmap == null || bitmap.PixelWidth != f.Width || bitmap.PixelHeight != f.Height || bitmap.Format != format)
            {
                bitmap = new WriteableBitmap(f.Width, f.Height, 96, 96, format, f.Bpp == 1 ? Bgr233.Palette() : null);
                screen.Source = bitmap;
                LabelText("Resolution", f.Width + " × " + f.Height + "  ·  标准 VNC");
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
                if (draggingWindow)
                {
                    long now = Stopwatch.GetTimestamp();
                    dragLongest = Math.Max(dragLongest, now - dragPrevious);
                    dragPrevious = now;
                    dragPresented++;
                }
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
            moveFlushTimer.Stop();
            pointerThrottle.Reset();
            Get<TextBlock>("Resolution").ToolTip = null;
            ReleaseInput();
            lastDrag = null;
            lastRemoteClipboard = null;
            Get<Popup>("ShortcutPopup").IsOpen = false;
            Get<Popup>("ModePopup").IsOpen = false;
            ClearRemoteCursor();
            if (fullscreen) Fullscreen();
            screen.Source = null;
            bitmap = null;
        }

        void FlushPendingMove(bool force)
        {
            if (session == null) { pointerThrottle.Reset(); return; }
            int x, y;
            byte mask;
            if (pointerThrottle.TryFlush(Stopwatch.GetTimestamp(), force, out x, out y, out mask))
                session.Pointer(x, y, mask, true);
        }

        internal void ApplyRemoteCursor(RemoteCursor data)
        {
            bool owned;
            Cursor next = data.CreateWpfCursor(out owned);
            Cursor previous = remoteCursor;
            bool previousOwned = ownsRemoteCursor;
            remoteCursor = next;
            ownsRemoteCursor = owned;
            UpdateScreenCursor();
            if (previousOwned && previous != null) previous.Dispose();
        }

        void UpdateScreenCursor()
        {
            screen.Cursor = watch.IsChecked == true ? null : remoteCursor;
        }

        void ClearRemoteCursor()
        {
            screen.Cursor = null;
            if (ownsRemoteCursor && remoteCursor != null) remoteCursor.Dispose();
            remoteCursor = null;
            ownsRemoteCursor = false;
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
            moveFlushTimer.Stop();
            FlushPendingMove(true);
            Locate(e);
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                if (bit == 1 && (buttons & 1) == 0)
                {
                    pressX = lastX;
                    pressY = lastY;
                    draggingWindow = false;
                }
                screen.CaptureMouse();
                buttons |= (byte)bit;
            }
            else buttons &= (byte)~bit;
            session.Pointer(lastX, lastY, buttons);
            if (buttons == 0)
            {
                if (draggingWindow) FinishDrag(true);
                screen.ReleaseMouseCapture();
            }
            e.Handled = true;
        }

        void ReleaseInput()
        {
            moveFlushTimer.Stop();
            FlushPendingMove(true);
            pointerThrottle.Reset();
            wheel.Reset();
            if (draggingWindow) FinishDrag(false);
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
            moveFlushTimer.Stop();
            FlushPendingMove(true);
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
