using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace MacVNC
{
    internal static partial class Smoke
    {
        static void TestMacLogin()
        {
            var user = shell.Get<TextBox>("Username");
            var password = shell.Get<PasswordBox>("Secret");
            var message = shell.Get<TextBlock>("Error");
            Check(shell.Get<StackPanel>("UserBlock").Visibility == Visibility.Visible, "Mac login by default");
            Click("Connect");
            Check(message.Text.Contains("用户名"), "Missing username");
            user.Text = "dev测试";
            Click("Connect");
            Check(message.Text.Contains("登录密码"), "Missing Mac password");
            password.Password = new string('测',22);
            Click("Connect");
            Check(message.Text.Contains("63"), "Mac credential length checked in UTF-8 bytes");
            Click("SwitchLogin");
            Check(password.Password == "" && user.Text == "" && shell.Get<StackPanel>("UserBlock").Visibility ==
                Visibility.Collapsed, "Discard credentials before switching authentication modes");
            Render("legacy",1060,704);
            password.Password = "abc";
            Click("SwitchLogin");
            Check(password.Password == "" && shell.Get<StackPanel>("UserBlock").Visibility ==
                Visibility.Visible, "Return to account mode with no VNC secret");
            MacExchange("unsupported");
            MacExchange("badsize");
            MacExchange("denied");
            MacExchange("ok");
        }

        static void ConfirmAppleRecord(NetworkStream stream, Wire wire, string group)
        {
            var start = new ProcessStartInfo
            {
                FileName = Environment.GetEnvironmentVariable("MACVNC_TEST_NODE") ?? "node.exe",
                Arguments = "tests/ard-fixture.cjs " + group,
                CreateNoWindow = true, UseShellExecute = false,
                RedirectStandardOutput = true, RedirectStandardInput = true
            };
            using (var peer = Process.Start(start))
            {
                byte[] challenge = Convert.FromBase64String(peer.StandardOutput.ReadLine());
                int size = (challenge[2] << 8) | challenge[3];
                stream.Write(challenge,0,3);
                stream.Write(challenge,3,challenge.Length - 3);
                byte[] response = wire.Take(128 + size);
                peer.StandardInput.WriteLine(Convert.ToBase64String(response));
                peer.StandardInput.Close();
                Check(peer.WaitForExit(4000) && peer.ExitCode == 0 && peer.StandardOutput.ReadLine() == "OK",
                    "Independent Node/OpenSSL ARD fixture, UTF-8 and long password, " + size + " bytes");
            }
        }

        static void MacExchange(string mode)
        {
            var listener = new TcpListener(IPAddress.Loopback,0);
            listener.Start();
            try
            {
                var accept = listener.BeginAcceptTcpClient(null,null);
                shell.Get<TextBox>("Port").Text = ((IPEndPoint)listener.LocalEndpoint).Port.ToString();
                shell.Get<TextBox>("Username").Text = "dev测试";
                shell.Get<PasswordBox>("Secret").Password = "Test-示例12345678!";
                shell.Get<CheckBox>("Remember").IsChecked = true;
                Click("Connect");
                Check(shell.Get<PasswordBox>("Secret").Password == "" &&
                    shell.Get<StackPanel>("Pending").Visibility == Visibility.Visible, "Account submission clears field");
                PumpUntil(() => accept.IsCompleted);
                using (var peer = listener.EndAcceptTcpClient(accept))
                {
                    peer.ReceiveTimeout = 7000;
                    var stream = peer.GetStream();
                    var wire = new Wire(stream);
                    Send(stream,Encoding.ASCII.GetBytes(mode == "denied" ? "RFB 003.008\n" : "RFB 003.889\n"));
                    Expect(wire, Encoding.ASCII.GetBytes("RFB 003.008\n"), "Mac account negotiates RFB 3.8");
                    if (mode == "unsupported")
                    {
                        Send(stream,2,1,2);
                        Check(stream.ReadByte() == -1, "No fallback to VNC password or None");
                    }
                    else
                    {
                        if (mode == "ok") Send(stream,4,30,33,36,35);
                        else Send(stream,4,2,1,30,33);
                        Check(wire.Byte() == 30, "Select Apple account authentication");
                        if (mode == "badsize")
                        {
                            Send(stream,0,2,255,255);
                            Check(stream.ReadByte() == -1, "Reject invalid DH length without a response");
                        }
                        else
                        {
                            ConfirmAppleRecord(stream,wire, mode == "ok" ? "modp2" : "modp14");
                            if (mode == "denied") Send(stream,0,0,0,1,0,0,0,0);
                            else
                            {
                                Send(stream,0,0,0,0);
                                Check(wire.Byte() == 1, "Shared session after ARD");
                                Send(stream,0,2,0,1);
                                Send(stream,new byte[16]);
                                Send(stream,0,0,0,3,77,97,99);
                                wire.Take(20);
                                wire.Take(2);
                                wire.Take(wire.U16() * 4);
                                Expect(wire,new byte[]{3,0,0,0,0,0,0,2,0,1}, "First request after Mac login");
                                Send(stream,0,0,0,1, 0,0,0,0,0,2,0,1, 0,0,0,0, 0x1F,0x00, 0x00,0xF8);
                                PumpUntil(() => shell.Get<Image>("Screen").Source != null);
                                var image = (BitmapSource)shell.Get<Image>("Screen").Source;
                                byte[] pixels = new byte[4];
                                image.CopyPixels(pixels,4,0);
                                Check(image.Format == System.Windows.Media.PixelFormats.Bgr565 &&
                                    pixels[0] == 0x1F && pixels[3] == 0xF8, "Mac account login to WPF first frame (default smooth)");
                                var saved = new AddressBook(data);
                                string json = File.ReadAllText(data);
                                Check(saved.Items.Count == 1 && !json.Contains("dev") && !json.Contains("Test-"),
                                    "Mac username and password absent from saved device");
                                saved.Update(saved.Items[0], null);
                                Click("Disconnect");
                            }
                        }
                    }
                }
                PumpUntil(() => shell.Get<StackPanel>("Form").Visibility == Visibility.Visible);
                string error = shell.Get<TextBlock>("Error").Text;
                Check(mode == "ok" ? error == "" : error.Contains(mode == "denied" ? "允许访问" :
                    mode == "badsize" ? "参数" : "ARD 30"), "Account result " + mode);
                Check(new AddressBook(data).Items.Count == 0, "No unintended account persistence");
            }
            finally { listener.Stop(); }
        }
    }
}
