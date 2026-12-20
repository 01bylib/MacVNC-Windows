using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Shell;
using System.Windows.Threading;

[assembly: AssemblyTitle("MacVNC")]
[assembly: AssemblyDescription("Windows 远程桌面客户端")]
[assembly: AssemblyVersion("0.4.3.0")]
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
        Device editing;
        bool editMode, legacy;
        string page = "Form";
        string previous;
        RfbClient session;
        FramePacer pacer;
        TextBox host, port, alias, username;
        PasswordBox password;
        CheckBox remember, readOnly;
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
            Title = "MacVNC 0.4.3";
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
            Get<Image>("Scenery").Source = Picture("Night.png");
            Get<Image>("Logo").Source = Icon;
            host = Get<TextBox>("Host");
            port = Get<TextBox>("Port");
            alias = Get<TextBox>("Alias");
            username = Get<TextBox>("Username");
            password = Get<PasswordBox>("Secret");
            remember = Get<CheckBox>("Remember");
            readOnly = Get<CheckBox>("ReadOnly");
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
                StopPacing();
                statsTimer.Stop();
                moveFlushTimer.Stop();
                ClearRemoteCursor();
                if (session != null) { session.Dispose(); session = null; }
            };
            PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (page == "Viewer" || e.Key != Key.Escape || Get<ComboBox>("Quality").IsDropDownOpen) return;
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
            double barScale = Math.Min(1, width / 980);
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
            ShowPart("UserBlock", !editMode && !legacy);
            ShowPart("SwitchLogin", !editMode);
            LabelText("SwitchText", legacy ? "改用 Mac 账户" : "改用 VNC 密码");
            LabelText("SecretLabel", legacy ? "VNC 专用密码" : "登录密码");
            LabelText("SecretHint", legacy ? "输入 VNC 专用密码" : "输入 Mac 登录密码");
            System.Windows.Automation.AutomationProperties.SetName(password, legacy ? "VNC 专用密码" : "Mac 登录密码");
            LabelText("Subtitle", editMode ? "仅在这台 Windows 电脑上保存设备信息。" :
                legacy ? "兼容模式仅接受独立的 VNC 密码，请勿输入系统密码。" : "使用目标 Mac 的本机账户登录。");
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
            if (edit) alias.Focus();
            else if (d != null) username.Focus();
            else host.Focus();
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
            LabelText("LibraryNote", "选择设备以填写连接地址。密码不会保存。");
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
                    try { book.Update(d, null); Library(); }
                    catch (ArgumentException ex) { LabelText("LibraryNote", ex.Message); }
                    catch { LabelText("LibraryNote", "无法移除设备，请检查本机文件权限。"); }
                };
                DockPanel.SetDock(remove, Dock.Right);
                DockPanel.SetDock(edit, Dock.Right);
                row.Children.Add(remove); row.Children.Add(edit);
                var names = new StackPanel();
                names.Children.Add(new TextBlock { Text = d.Name, FontSize = 16, Foreground = Brushes.White,
                    FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                names.Children.Add(new TextBlock { Text = d.Address + (d.ReadOnly ? "   ·   仅查看" : ""),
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

            Login login;
            try
            {
                using (var secret = password.SecurePassword)
                    login = legacy ? (Login)new VncLogin(secret) : new MacLogin(username.Text, secret);
            }
            catch (ArgumentException e)
            {
                LabelText("Error", e.Message);
                if (!legacy && (string.IsNullOrWhiteSpace(username.Text) || e.Message.StartsWith("用户名")))
                    username.Focus();
                else password.Focus();
                return;
            }

            password.Clear();
            saveWarning = "";
            LabelText("Status", "正在连接…");
            LabelText("Target", d.Address);
            Page("Pending");
            var current = new RfbClient((DisplayMode)Get<ComboBox>("Quality").SelectedIndex);
            session = current;
            current.Progress += message => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (session == current) LabelText("Status", message);
            }));
            pacer = new FramePacer(Dispatcher, () =>
            {
                if (session != current) return true;
                if (!current.Frames.TryPresent(TryDisplayFrame, outputRate)) return false;
                if (page == "Pending")
                {
                    if (remember.IsChecked == true && book != null)
                    {
                        var existing = book.Find(d);
                        if (existing != null) d.Name = existing.Name;
                        try { book.Update(existing, d); }
                        catch { saveWarning = "未能保存设备，请检查本机文件权限。"; }
                    }
                    StartViewer(d);
                }
                return true;
            }, outputRate, OutputSlot);
            pacer.SetPaused(WindowState == WindowState.Minimized);
            current.Updated += pacer.Notify;
            current.CursorUpdated += cursor => Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (session == current) ApplyRemoteCursor(cursor);
            }));
            current.Ended += message => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (session == current) EndSession(message);
            }));
            current.Start(d, login);
        }

        void StopPacing()
        {
            if (pacer == null) return;
            pacer.Dispose();
            pacer = null;
        }

        public void EndSession(string reason)
        {
            StopPacing();
            StopViewer();
            if (session != null) session.Dispose();
            session = null;
            Page("Form");
            LabelText("Error", string.IsNullOrEmpty(reason) ? saveWarning ?? "" : reason);
            password.Focus();
        }
    }
}
