using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;

using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace MacVNC
{
    // One reader/decoder, one ordered writer. No network operations on the UI thread.
    internal sealed class RfbClient : IDisposable
    {
        readonly object sync = new object();
        readonly BlockingCollection<byte[]> output = new BlockingCollection<byte[]>(512);
        volatile bool closed;
        TcpClient client;
        NetworkStream network;
        Wire input;
        Framebuffer frame;
        string sendFailure;
        public event Action<Framebuffer> Updated;
        public event Action<string> Progress;
        public event Action<string> Ended;

        public void Start(Device device, Login login)
        {
            try
            {
                new Thread(() => Run(device, login)) { IsBackground = true, Name = "VNC reader" }.Start();
            }
            catch { login.Dispose(); throw; }
        }

        void Run(Device device, Login login)
        {
            string reason = "连接已断开。";
            try
            {
                Connect(device);
                network = client.GetStream();
                input = new Wire(new BufferedStream(network, 65536));
                if (Progress != null) Progress(login is MacLogin ? "正在验证 Mac 账户…" : "正在验证 VNC 密码…");
                Handshake(login);
                if (Progress != null) Progress("正在接收桌面…");
                new Thread(WriteLoop) { IsBackground = true, Name = "VNC writer" }.Start();
                Request(false);
                bool received = false;
                while (!closed)
                {
                    switch (input.Byte())
                    {
                        case 0:
                            bool resize = Update();
                            if (frame.Right > 0)
                            {
                                if (!received) { client.ReceiveTimeout = 0; received = true; }
                                if (Updated != null) Updated(frame);
                            }
                            Request(!resize);
                            break;
                        case 2: break; // Bell
                        case 3: input.Take(3); input.SkipText(); break; // Never sync the local clipboard.
                        default: throw new InvalidDataException("收到不支持的 VNC 消息，已断开。");
                    }
                }
            }
            catch (InvalidDataException e) { reason = e.Message; }
            catch (TimeoutException) { reason = "连接超时，请检查 Mac 地址和网络。"; }
            catch (SocketException e)
            {
                reason = e.SocketErrorCode == SocketError.HostNotFound || e.SocketErrorCode == SocketError.NoData
                    ? "找不到主机名，请尝试使用 Mac 的 IP 地址。"
                    : "无法连接，请检查地址、端口和 Mac 的屏幕共享。";
            }
            catch (EndOfStreamException) { reason = "远端已结束连接，请检查 Mac 的屏幕共享设置。"; }
            catch (IOException) { reason = "网络连接中断或超时，请检查网络后重试。"; }
            catch (CryptographicException) { reason = login is MacLogin
                ? "Mac 账户密钥协商失败，请检查系统加密策略和共享服务。"
                : "系统无法使用此 VNC 密码，请在 Mac 上更换独立密码。"; }
            catch (Exception) { reason = "连接失败，请核对网络和 Mac 共享设置。"; }
            finally
            {
                login.Dispose();
                Dispose();
                if (Ended != null) Ended(sendFailure ?? reason);
            }
        }

        void Connect(Device d)
        {
            var dns = Dns.BeginGetHostAddresses(d.Host, null, null);
            using (var wait = dns.AsyncWaitHandle)
                if (!wait.WaitOne(5000)) throw new TimeoutException();
            var addresses = Dns.EndGetHostAddresses(dns);
            if (addresses.Length == 0) throw new SocketException((int)SocketError.HostNotFound);
            Exception last = new TimeoutException();
            var timer = System.Diagnostics.Stopwatch.StartNew();
            foreach (IPAddress ip in addresses)
            {
                int left = 9000 - (int)timer.ElapsedMilliseconds;
                if (left <= 0) break;
                lock (sync)
                {
                    if (closed) throw new ObjectDisposedException("client");
                    client = new TcpClient(ip.AddressFamily) { NoDelay = true, SendTimeout = 6000, ReceiveTimeout = 15000 };
                }
                try
                {
                    var ar = client.BeginConnect(ip, d.Port, null, null);
                    using (var wait = ar.AsyncWaitHandle)
                    {
                        if (wait.WaitOne(Math.Min(left, 4500))) { client.EndConnect(ar); return; }
                    }
                    last = new TimeoutException();
                }
                catch (SocketException e) { last = e; }
                client.Close();
            }
            throw last;
        }

        void Write(byte[] data) { network.Write(data, 0, data.Length); }

        void Handshake(Login login)
        {
            bool mac = login is MacLogin;
            string banner = Encoding.ASCII.GetString(input.Take(12));
            string reply;
            switch (banner)
            {
                // Apple advertises its account login in the RFB 3.8 security type list.
                case "RFB 003.889\n": reply = mac ? "RFB 003.008\n" : "RFB 003.003\n"; break;
                case "RFB 003.003\n": case "RFB 003.007\n": case "RFB 003.008\n": reply = banner; break;
                default: throw new InvalidDataException("该端口未提供支持的 VNC 服务。");
            }
            Write(Encoding.ASCII.GetBytes(reply));
            string unsupported = mac
                ? "对方未提供 Mac 账户认证（ARD 30），请核对屏幕共享地址和端口。"
                : "未提供 VNC 密码认证。请改用 Mac 账户，或检查 VNC 显示程序设置。";
            if (reply == "RFB 003.003\n")
            {
                if (input.I32() != login.Type) throw new InvalidDataException(unsupported);
            }
            else
            {
                int count = input.Byte();
                if (count == 0) throw new InvalidDataException("远端拒绝建立会话，请检查共享权限或稍后再试。");
                // Never forward a system password through another scheme or automatically retry.
                if (Array.IndexOf(input.Take(count), login.Type) < 0) throw new InvalidDataException(unsupported);
                Write(new byte[] { login.Type });
            }
            byte[] response;
            using (login) response = login.Answer(input);
            try { Write(response); }
            finally { Array.Clear(response, 0, response.Length); }
            int result = input.I32();
            if (result != 0) throw new InvalidDataException(result == 2
                ? "Mac 暂时拒绝连接，请稍后再试。"
                : mac ? "Mac 账户验证失败，请核对用户名、登录密码和屏幕共享的允许访问列表。"
                      : "验证失败，请检查 VNC 专用密码。");
            Write(new byte[] { 1 }); // Shared session
            frame = new Framebuffer(input.U16(), input.U16());
            input.Take(16);
            input.SkipText();
            // Little-endian true colour, 32 bpp with 24 significant bits, WPF Bgr32.
            Write(new byte[] { 0,0,0,0, 32,24,0,1, 0,255,0,255,0,255, 16,8,0, 0,0,0 });
            Write(new byte[] { 2,0,0,4, 0,0,0,1, 0,0,0,5, 0,0,0,0, 255,255,255,33 });
        }

        bool Update()
        {
            input.Byte();
            int count = input.U16();
            frame.ResetDirty();
            for (int i = 0; i < count; i++)
            {
                int x = input.U16(), y = input.U16(), w = input.U16(), h = input.U16(), encoding = input.I32();
                if (encoding == -223)
                {
                    if (i != count - 1) throw new InvalidDataException("远端尺寸更新顺序无效。");
                    frame.Resize(w, h);
                    return true;
                }
                frame.Decode(input, encoding, x, y, w, h);
            }
            return false;
        }

        void Request(bool incremental)
        {
            int w = frame.Width, h = frame.Height;
            Enqueue(new byte[] { 3, (byte)(incremental ? 1 : 0), 0,0,0,0,
                (byte)(w >> 8), (byte)w, (byte)(h >> 8), (byte)h });
        }

        public void Pointer(int x, int y, byte mask)
        {
            Enqueue(new byte[] { 5, mask, (byte)(x >> 8), (byte)x, (byte)(y >> 8), (byte)y });
        }

        public void Key(uint symbol, bool down)
        {
            Enqueue(new byte[] { 4, (byte)(down ? 1 : 0), 0,0, (byte)(symbol >> 24),
                (byte)(symbol >> 16), (byte)(symbol >> 8), (byte)symbol });
        }

        void Enqueue(byte[] data)
        {
            lock (sync)
            {
                if (closed || output.TryAdd(data)) return;
                sendFailure = "网络响应过慢，已停止会话。";
                Dispose();
            }
        }

        void WriteLoop()
        {
            try
            {
                foreach (byte[] data in output.GetConsumingEnumerable())
                {
                    if (closed) return;
                    Write(data);
                }
            }
            catch (Exception) { Dispose(); }
        }

        public void Dispose()
        {
            lock (sync)
            {
                if (closed) return;
                closed = true;
                output.CompleteAdding();
                if (client != null) client.Close();
            }
        }
    }
}
