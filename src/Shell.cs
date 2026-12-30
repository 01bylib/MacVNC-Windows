using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Shell;
using System.Windows.Threading;

[assembly: AssemblyTitle("MacVNC")]
[assembly: AssemblyDescription("Windows 远程桌面客户端")]
[assembly: AssemblyVersion("1.2.1.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace MacVNC
{
    internal sealed partial class Shell : Window
    {
        [STAThread]
        public static void Main()
        {
            var app = new Application();
            app.Run(new Shell(Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData), "MacVNC", "devices.json")));
        }

        public Grid Root { get; private set; }
        AddressBook book;
        CredentialVault vault;
        Device editing;
        bool editMode, legacy;
        string page = "Form";
        string previous;
        RfbClient session;
        SessionAuth activeAuth;
        FramePacer pacer;
        int lanScanId;
        TextBox host, port, alias, username;
        PasswordBox password;
        CheckBox remember, rememberSecret, readOnly;
        public T Get<T>(string name) where T : FrameworkElement { return (T)Root.FindName(name); }
        void ShowPart(string name, bool show)
        {
            Get<FrameworkElement>(name).Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }
        void On(string name, Action action)
        {
            Get<Button>(name).Click += delegate { action(); };
        }
        void LabelText(string name, string text) { Get<TextBlock>(name).Text = text; }
        static Stream Resource(string name) { return Assembly.GetExecutingAssembly().GetManifestResourceStream(name); }
        static BitmapSource Picture(string name)
        {
            using (var stream = Resource(name))
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.StreamSource = stream;
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.EndInit();
                image.Freeze();
                return image;
            }
        }

        public Shell(string path)
        {
            Title = "MacVNC 1.2.1";
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Width = Math.Min(1060, SystemParameters.WorkArea.Width);
            Height = Math.Min(704, SystemParameters.WorkArea.Height);
            MinWidth = Math.Min(760, Width);
            MinHeight = Math.Min(500, Height);
            WindowStyle = WindowStyle.None;
            WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0,
                CornerRadius = new CornerRadius(0), GlassFrameThickness = new Thickness(0),
                ResizeBorderThickness = new Thickness(6), UseAeroCaptionButtons = false });
            Background = Brushes.Black;
            using (var xaml = Resource("Shell.xaml")) Root = (Grid)XamlReader.Load(xaml);
            Content = Root;
            using (var stream = Resource("MacVNC.ico"))
            {
                var icon = new IconBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                Icon = icon.Frames[icon.Frames.Count - 1];
            }
            Get<Image>("Scenery").Source = Picture("Night.jpg");
            Get<Image>("Logo").Source = Icon;
            host = Get<TextBox>("Host");
            port = Get<TextBox>("Port");
            alias = Get<TextBox>("Alias");
            username = Get<TextBox>("Username");
            password = Get<PasswordBox>("Secret");
            remember = Get<CheckBox>("Remember");
            rememberSecret = Get<CheckBox>("RememberSecret");
            readOnly = Get<CheckBox>("ReadOnly");
            vault = new CredentialVault(Path.ChangeExtension(path, ".credentials.dat"));
            try { book = new AddressBook(path); }
            catch
            {
                LabelText("LibraryNote", "本地设备文件无法读取，请检查 devices.json。仍可使用快速连接。");
                Get<Button>("New").IsEnabled = remember.IsEnabled = false;
            }
            host.TextChanged += delegate { ShowPart("HostHint", host.Text.Length == 0); AddressChanged(); };
            port.TextChanged += delegate { AddressChanged(); };
            alias.TextChanged += delegate { ShowPart("AliasHint", alias.Text.Length == 0); };
            username.TextChanged += delegate { ShowPart("UserHint", username.Text.Length == 0); AddressChanged(); };
            password.PasswordChanged += delegate
            {
                using (var secret = password.SecurePassword) ShowPart("SecretHint", secret.Length == 0);
                LabelText("Error", "");
            };
            On("Exit", Close);
            On("Min", () => WindowState = WindowState.Minimized);
            On("Max", Maximize);
            On("SwitchLogin", () => SetLoginMode(!legacy));
            On("ScanLan", StartLanScan);
            On("RescanLan", StartLanScan);
            On("Guide", Guide);
            On("Explain", Guide);
            On("Back", Back);
            On("Quick", () => { if (editMode) Prepare(null, false); else Page("Form"); });
            On("Devices", Library);
            On("New", () => Prepare(null, true));
            On("CancelEdit", Library);
            On("Connect", Submit);
            On("Stop", () => EndSession(""));
            MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
            {
                if (fullscreen || e.GetPosition(this).Y > 58) return;
                if (e.ClickCount == 2) Maximize();
                else if (e.LeftButton == MouseButtonState.Pressed) DragMove();
            };
            SizeChanged += delegate { Layout(ActualWidth, ActualHeight); };
            Closed += delegate
            {
                Interlocked.Increment(ref lanScanId);
                DisposeWindowHooks();
                StopPacing();
                statsTimer.Stop();
                moveFlushTimer.Stop();
                ClearRemoteCursor();
                if (session != null) { session.Dispose(); session = null; }
                if (activeAuth != null) { activeAuth.Dispose(); activeAuth = null; }
            };
            PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key != Key.Escape) return;
                if (Get<Popup>("LanPopup").IsOpen) { Get<Popup>("LanPopup").IsOpen = false; e.Handled = true; return; }
                if (Get<Popup>("ShortcutPopup").IsOpen) { Get<Popup>("ShortcutPopup").IsOpen = false; e.Handled = true; return; }
                if (Get<Popup>("ModePopup").IsOpen) { Get<Popup>("ModePopup").IsOpen = false; e.Handled = true; return; }
                if (page == "Viewer" || Get<ComboBox>("Quality").IsDropDownOpen) return;
                if (page == "Pending") EndSession("");
                else if (page == "Help") Back();
                else if (editMode) Library();
                else Page("Form");
                e.Handled = true;
            };
            InitViewer();
            Layout(Width, Height);
        }

        public void Layout(double width, double height)
        {
            double zoom = Math.Min(1.0, height / 640.0);
            Get<Grid>("Home").LayoutTransform = new ScaleTransform(zoom, zoom);
            double w = width / zoom;
            double art = w < 885 ? 0 : Math.Max(365, Math.Min(w * .46, w - 520));
            Get<Grid>("Home").ColumnDefinitions[0].Width = new GridLength(art);
            ShowPart("Art", art > 0);
            Get<Grid>("Panel").Margin = new Thickness(w < 970 ? 26 : 38, 0, w < 970 ? 26 : 38, 0);
            double barScale = Math.Min(1, width / 1240);
            Get<Grid>("Bar").LayoutTransform = new ScaleTransform(barScale, barScale);
        }

        void Maximize()
        {
            if (fullscreen) Fullscreen();
            else WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        public void Page(string next)
        {
            page = next;
            Get<Popup>("LanPopup").IsOpen = false;
            Get<Popup>("ShortcutPopup").IsOpen = false;
            Get<Popup>("ModePopup").IsOpen = false;
            ShowPart("Home", next != "Viewer");
            foreach (string p in new [] { "Form", "Pending", "Library", "Help", "Viewer" })
                ShowPart(p, p == next);
            Get<Button>("Quick").Tag = next == "Form" && !editMode ? "active" : "";
            Get<Button>("Devices").Tag = next == "Library" || (next == "Form" && editMode) ? "active" : "";
            Get<StackPanel>("Tabs").IsEnabled = Get<Button>("Guide").IsEnabled = next != "Pending";
            if (next == "Pending") Get<Button>("Stop").Focus();
        }

        void AddressChanged()
        {
            password.Clear();
            LabelText("Error", "");
        }

        void SetLoginMode(bool useVnc)
        {
            legacy = useVnc;
            username.Clear();
            AddressChanged();
            rememberSecret.IsChecked = false;
            ShowPart("UserBlock", !editMode && !legacy);
            ShowPart("SwitchLogin", !editMode);
            LabelText("SwitchText", legacy ? "改用 Mac 账户" : "改用 VNC 密码");
            LabelText("SecretLabel", legacy ? "VNC 专用密码" : "登录密码");
            LabelText("SecretHint", legacy ? "输入 VNC 专用密码" : "输入 Mac 登录密码");
            System.Windows.Automation.AutomationProperties.SetName(password, legacy ? "VNC 专用密码" : "Mac 登录密码");
            LabelText("Subtitle", editMode ? "仅在这台 Windows 电脑上保存设备信息。" :
                legacy ? "兼容模式仅接受独立的 VNC 密码，请勿输入系统密码。" : "Mac 端免安装，使用 Mac 本机账户登录。");
            LabelText("GuideAuth", legacy ? "使用独立的 VNC 密码" : "允许你的 Mac 账户访问");
            LabelText("GuideAuthText", legacy
                ? "仅当 Mac 已允许 VNC 显示程序使用密码控制屏幕时，使用该专用密码。要用用户名和登录密码，请切回 Mac 账户模式。"
                : "在「允许访问」中确认该用户有权限。使用 Mac 登录用户名和密码即可，无需开启 VNC 专用密码。");
            Get<Grid>("Destination").Margin = new Thickness(0, legacy ? 30 : 21, 0, 0);
        }

        void Guide()
        {
            if (page == "Help") { Back(); return; }
            previous = page;
            Get<Button>("Back").Content = editMode || page == "Library" ? "返回" : "返回连接";
            Page("Help");
        }
        void Back() { Page(previous ?? "Form"); }

        void Prepare(Device d, bool edit)
        {
            editMode = edit;
            editing = edit ? d : null;
            alias.Text = edit && d != null ? d.Name : "";
            host.Text = d == null ? "" : d.Host;
            port.Text = d == null ? "5900" : d.Port.ToString();
            remember.IsChecked = d != null && !edit;
            readOnly.IsChecked = d != null && d.ReadOnly;
            password.Clear();
            LabelText("Error", "");
            LabelText("Heading", edit ? (d == null ? "添加设备" : "编辑设备") : "连接到 Mac");
            SetLoginMode(false);
            LabelText("ActionText", edit ? "保存设备" : "连接");
            ShowPart("AliasBlock", edit);
            ShowPart("CancelEdit", edit);
            foreach (var part in new [] { "Notice", "SecretBlock", "Remember", "ActionIcon", "Quality" }) ShowPart(part, !edit);
            Page("Form");
            bool filledSecret = !edit && d != null && TryFillSavedCredential(d.Address);
            if (edit) alias.Focus();
            else if (filledSecret) Get<Button>("Connect").Focus();
            else if (d != null) username.Focus();
            else host.Focus();
        }

        bool TryFillSavedCredential(string address)
        {
            if (vault == null || string.IsNullOrEmpty(address)) return false;
            string savedUser;
            SecureString savedSecret;
            bool useLegacy = false;
            if (!vault.TryLoad(address, false, out savedUser, out savedSecret))
            {
                if (!vault.TryLoad(address, true, out savedUser, out savedSecret)) return false;
                useLegacy = true;
            }
            using (savedSecret)
            {
                if (legacy != useLegacy) SetLoginMode(useLegacy);
                if (!useLegacy) username.Text = savedUser;
                password.Password = CredentialVault.FromSecureString(savedSecret);
                rememberSecret.IsChecked = true;
                return true;
            }
        }

        void Library()
        {
            if (editMode) Prepare(null, false);
            password.Clear();
            Page("Library");
            var rows = Get<StackPanel>("Rows");
            rows.Children.Clear();
            ShowPart("Empty", false);
            if (book == null) return;
            try { book.Refresh(); }
            catch { LabelText("LibraryNote", "暂时无法读取设备文件，请稍后再试。"); return; }
            LabelText("LibraryNote", "选择设备以填写连接地址。仅勾选「记住密码」的设备才会本机加密保存凭据。");
            ShowPart("Empty", book.Items.Count == 0);
            foreach (Device d in book.Items)
            {
                var row = new DockPanel { Margin = new Thickness(0,0,4,0) };
                var edit = new Button { Content = "编辑", VerticalAlignment = VerticalAlignment.Center };
                var remove = new Button { Content = "移除", VerticalAlignment = VerticalAlignment.Center,
                    Foreground = new SolidColorBrush(Color.FromRgb(255,162,157)) };
                edit.Click += delegate { Prepare(d, true); };
                remove.Click += delegate
                {
                    if (MessageBox.Show(this, "从本机移除 " + d.Address + "？", "移除设备",
                        MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                    try
                    {
                        book.Update(d, null);
                        if (vault != null) vault.RemoveAll(d.Address);
                        Library();
                    }
                    catch (ArgumentException ex) { LabelText("LibraryNote", ex.Message); }
                    catch { LabelText("LibraryNote", "无法移除设备，请检查本机文件权限。"); }
                };
                DockPanel.SetDock(remove, Dock.Right);
                DockPanel.SetDock(edit, Dock.Right);
                row.Children.Add(remove); row.Children.Add(edit);
                var names = new StackPanel();
                names.Children.Add(new TextBlock { Text = d.Name, FontSize = 16, Foreground = Brushes.White,
                    FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                bool hasCred = vault != null && vault.HasAny(d.Address);
                names.Children.Add(new TextBlock { Text = d.Address + (d.ReadOnly ? "   ·   仅查看" : "") + (hasCred ? "   ·   已记住密码" : ""),
                    Margin = new Thickness(0,4,0,0), Foreground = (Brush)Root.Resources["Muted"],
                    FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
                var choose = new Button { Content = names, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    ToolTip = "连接到 " + d.Address, Padding = new Thickness(14,12,10,12) };
                choose.Click += delegate { Prepare(d, false); };
                row.Children.Add(choose);
                rows.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb(26,34,46)),
                    CornerRadius = new CornerRadius(10), Child = row, Margin = new Thickness(0,0,0,10) });

            }
        }

        void StartLanScan()
        {
            int token = Interlocked.Increment(ref lanScanId);
            var popup = Get<Popup>("LanPopup");
            var items = Get<StackPanel>("LanItems");
            var rescan = Get<Button>("RescanLan");
            items.Children.Clear();
            LabelText("LanStatus", "正在扫描局域网中的 Mac…");
            rescan.IsEnabled = false;
            popup.IsOpen = true;
            new Thread(() =>
            {
                List<DiscoveredMac> found;
                try { found = LanDiscovery.Scan(1500, () => Volatile.Read(ref lanScanId) != token); }
                catch { found = new List<DiscoveredMac>(); }
                if (Volatile.Read(ref lanScanId) != token) return;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (Volatile.Read(ref lanScanId) != token) return;
                    rescan.IsEnabled = true;
                    ShowDiscoveredMacs(found);
                }));
            }) { IsBackground = true, Name = "LAN discovery" }.Start();
        }

        internal void ShowDiscoveredMacs(IList<DiscoveredMac> found)
        {
            var items = Get<StackPanel>("LanItems");
            items.Children.Clear();
            if (found == null || found.Count == 0)
            {
                LabelText("LanStatus", "未发现开启屏幕共享的 Mac");
                items.Children.Add(new TextBlock
                {
                    Text = "请确认 Mac 与本机在同一局域网，并已在「系统设置 → 通用 → 共享」开启屏幕共享。",
                    Foreground = (Brush)Root.Resources["Muted"],
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(6, 2, 6, 4)
                });
                return;
            }
            LabelText("LanStatus", "发现 " + found.Count + " 台局域网 Mac");
            foreach (DiscoveredMac mac in found)
            {
                DiscoveredMac picked = mac;
                var info = new StackPanel();
                info.Children.Add(new TextBlock
                {
                    Text = picked.Name,
                    Foreground = Brushes.White,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 14,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                string detail = picked.Endpoint;
                if (!string.IsNullOrEmpty(picked.Host) && !detail.StartsWith(picked.Host, StringComparison.OrdinalIgnoreCase))
                    detail += "  ·  " + picked.Host;
                info.Children.Add(new TextBlock
                {
                    Text = detail,
                    Foreground = (Brush)Root.Resources["Muted"],
                    FontSize = 12,
                    Margin = new Thickness(0, 2, 0, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                var pick = new Button
                {
                    Content = info,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(10, 8, 10, 8),
                    Margin = new Thickness(0, 2, 0, 0)
                };
                pick.Click += delegate
                {
                    host.Text = string.IsNullOrEmpty(picked.Address) ? picked.Host : picked.Address;
                    port.Text = picked.Port.ToString();
                    if (editMode && string.IsNullOrWhiteSpace(alias.Text)) alias.Text = picked.Name;
                    Get<Popup>("LanPopup").IsOpen = false;
                    if (editMode) alias.Focus();
                    else if (!legacy) username.Focus();
                    else password.Focus();
                };
                items.Children.Add(pick);
            }
        }

        string saveWarning;
        void Submit()
        {
            if (session != null || page != "Form") return;
            Device d;
            try
            {
                d = Device.Parse(host.Text, port.Text, editMode ? alias.Text : "", readOnly.IsChecked == true);
                if (editMode)
                {
                    book.Update(editing, d);
                    Library();
                    return;
                }
            }
            catch (ArgumentException e) { LabelText("Error", e.Message); return; }
            catch { LabelText("Error", "无法保存地址，请检查本机文件权限。"); return; }

            SessionAuth auth = null;
            Login login;
            try
            {
                using (var secret = password.SecurePassword)
                {
                    auth = new SessionAuth(d, legacy, username.Text, secret,
                        remember.IsChecked == true, rememberSecret.IsChecked == true);
                    login = auth.CreateLogin();
                }
            }
            catch (ArgumentException e)
            {
                if (auth != null) auth.Dispose();
                LabelText("Error", e.Message);
                if (!legacy && (string.IsNullOrWhiteSpace(username.Text) || e.Message.StartsWith("用户名")))
                    username.Focus();
                else password.Focus();
                return;
            }

            password.Clear();
            saveWarning = "";
            if (activeAuth != null) activeAuth.Dispose();
            activeAuth = auth;
            LabelText("Status", "正在连接…");
            LabelText("Target", d.Address);
            Page("Pending");
            StartSession(auth, login, (DisplayMode)Get<ComboBox>("Quality").SelectedIndex, false);
        }

        static string ModeLabel(DisplayMode mode)
        {
            return mode == DisplayMode.Economy ? "省流" :
                mode == DisplayMode.Smooth ? "流畅" :
                mode == DisplayMode.Compatible ? "兼容" : "均衡";
        }

        void StartSession(SessionAuth auth, Login login, DisplayMode mode, bool switching)
        {
            var current = new RfbClient(mode);
            current.ClipboardEnabled = clipboardSync.IsChecked == true;
            session = current;
            if (switching)
            {
                LabelText("Resolution", "正在切换至 " + ModeLabel(mode) + " 模式…");
                UpdateModeButton(mode);
            }
            current.Progress += message => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (session == current && page == "Pending") LabelText("Status", message);
            }));
            pacer = new FramePacer(Dispatcher, () =>
            {
                if (session != current) return true;
                if (!current.Frames.TryPresent(TryDisplayFrame)) return false;
                if (page == "Pending")
                {
                    if (auth.SaveDevice && book != null)
                    {
                        var existing = book.Find(auth.Device);
                        if (existing != null) auth.Device.Name = existing.Name;
                        try { book.Update(existing, auth.Device); }
                        catch { saveWarning = "未能保存设备，请检查本机文件权限。"; }
                    }
                    try { auth.SaveTo(vault); }
                    catch { saveWarning = "未能保存加密凭据，请检查本机权限。"; }
                    StartViewer(auth.Device);
                }
                return true;
            });
            pacer.SetPaused(WindowState == WindowState.Minimized);
            current.Updated += pacer.Notify;
            current.CursorUpdated += cursor => Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (session == current) ApplyRemoteCursor(cursor);
            }));
            current.ClipboardReceived += text => Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (session == current) ApplyRemoteClipboard(text);
            }));
            current.Ended += message => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (session == current) EndSession(message);
            }));
            current.Start(auth.Device, login);
        }

        internal void SwitchMode(DisplayMode nextMode)
        {
            Get<Popup>("ModePopup").IsOpen = false;
            if (session == null || activeAuth == null || session.Mode == nextMode) return;
            Login nextLogin;
            try { nextLogin = activeAuth.CreateLogin(); }
            catch { return; }
            Get<ComboBox>("Quality").SelectedIndex = (int)nextMode;
            ReleaseInput();
            StopPacing();
            RfbClient previousClient = session;
            session = null;
            previousClient.Dispose();
            lastDrag = null;
            ResetStats();
            StartSession(activeAuth, nextLogin, nextMode, true);
            screen.Focus();
        }

        void StopPacing()
        {
            if (pacer == null) return;
            pacer.Dispose();
            pacer = null;
        }

        static bool IsAuthFailure(string reason)
        {
            return !string.IsNullOrEmpty(reason) &&
                (reason.Contains("验证失败") || reason.Contains("ARD 30") || reason.Contains("密码"));
        }

        public void EndSession(string reason)
        {
            string lastAddress = activeAuth != null ? activeAuth.Device.Address : null;
            bool hadSavedSecret = activeAuth != null && activeAuth.SaveSecret;
            StopPacing();
            StopViewer();
            if (session != null) session.Dispose();
            session = null;
            if (activeAuth != null) { activeAuth.Dispose(); activeAuth = null; }
            Page("Form");
            bool refilled = !string.IsNullOrEmpty(lastAddress) && hadSavedSecret && !IsAuthFailure(reason) &&
                TryFillSavedCredential(lastAddress);
            LabelText("Error", string.IsNullOrEmpty(reason) ? saveWarning ?? "" : reason);
            if (refilled) Get<Button>("Connect").Focus();
            else password.Focus();
        }
    }
}
