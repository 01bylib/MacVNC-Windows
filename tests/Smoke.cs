using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.Windows.Threading;

namespace MacVNC
{
    internal static partial class Smoke
    {
        static int count;
        static void Check(bool ok, string context)
        {
            if (!ok) throw new Exception("FAILED " + context);
            count++;
            Console.WriteLine("OK " + context);
        }

        static void Click(string id)
        {
            shell.Get<Button>(id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        static Shell shell;
        static string data;
        [STAThread]
        static int Main()
        {
            try
            {
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                data = Path.GetFullPath(Path.Combine("build", Guid.NewGuid().ToString("N") + ".json"));
                shell = new Shell(data);
                Render("home", 1060, 704);
                Render("compact", 800, 525);
                Check(shell.Get<TextBlock>("Subtitle").Text.Contains("免安装"), "Connection explains Mac needs no extra software");
                Click("Guide");
                Render("guide", 1060, 704);
                Render("compact-guide", 900, 600);
                Render("small-guide", 760, 500);
                var back = shell.Get<Button>("Back");
                Check(back.TranslatePoint(new Point(0,back.ActualHeight),shell.Root).Y <= 500,
                    "Setup instructions fit at minimum size");
                Click("Back");
                Click("Devices");
                Click("New");
                shell.Get<TextBox>("Alias").Text = "工作室的 Mac mini";
                shell.Get<TextBox>("Host").Text = "mac-mini.local";
                Render("edit", 1060, 704);
                Click("Connect");
                Check(new AddressBook(data).Items.Count == 1, "Address book round trip");
                Render("devices", 1060, 704);
                Click("Quick");
                shell.StartViewer(Device.Parse("127.0.0.1","5900","",true));
                var frame = new Framebuffer(1280, 720);
                for (int i = 0; i < 1280 * 720; i++)
                {
                    int x = i % 1280, y = i / 1280;
                    frame.Pixels[i*4] = (byte)(80 + x / 11);
                    frame.Pixels[i*4+1] = (byte)(43 + y / 6);
                    frame.Pixels[i*4+2] = (byte)(33 + x / 17);
                }
                shell.DisplayFrame(frame);
                Render("viewer", 1060, 704);
                Check(shell.Root.FindName("OutputRate") == null && shell.Get<TextBlock>("Resolution").Text.Contains("标准 VNC"),
                    "No fixed output selector or claimed refresh rate");
                Render("viewer-compact", 760, 500);
                var disconnect = shell.Get<Button>("Disconnect");
                var tools = shell.Get<Grid>("WindowTools");
                Check(disconnect.TranslatePoint(new Point(disconnect.ActualWidth,0), tools).X <= 0,
                    "Compact toolbar clears title bar controls");
                Click("Scale");
                Render("native", 1060, 704);
                Click("Disconnect");
                ProtocolTests();
                File.Delete(data);
                Console.WriteLine("PASS " + count + " checks");
                return 0;
            }
            catch (Exception e) { Console.WriteLine(e); return 1; }
        }

        static void Render(string name, int w, int h)
        {
            shell.Layout(w, h);
            var root = shell.Root;
            root.Measure(new Size(w,h));
            root.Arrange(new Rect(0,0,w,h));
            root.UpdateLayout();
            var image = new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
            image.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var file = File.Create("build/" + name + ".png")) encoder.Save(file);
            Check(image.PixelWidth == w, "Render " + name);
        }


    }
}
