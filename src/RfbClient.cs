using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace MacVNC
{
    internal enum DisplayMode { Balanced, Smooth, Compatible, Economy }

    // One reader/decoder, one ordered writer. No network operations on the UI thread.
    internal sealed class RfbClient : IDisposable
    {
        readonly object sync = new object();
        readonly object dragGate = new object();
        readonly object requestGate = new object();
        readonly Outbox output = new Outbox();
        public readonly FrameMailbox Frames = new FrameMailbox();
        public readonly DisplayMode Mode;
        public bool LowLatency { get { return Mode == DisplayMode.Smooth || Mode == DisplayMode.Economy; } }
        public long ReceivedBytes { get { return input == null ? 0L : input.BytesRead; } }
        public volatile string LastEncoding = "";
        volatile int lastUpdateMs;
        public int LastUpdateMs { get { return lastUpdateMs; } }
        long decoded, receiveTicks, waitTicks;
        public long ReceiveTicks { get { return Interlocked.Read(ref receiveTicks); } }
        public long WaitTicks { get { return Interlocked.Read(ref waitTicks); } }
        public long DecodedUpdates { get { return Interlocked.Read(ref decoded); } }
        bool continuousOffered;
        volatile bool continuous;
        public bool Continuous { get { return continuous; } }
        volatile bool hasRemoteCursor;
        public bool HasRemoteCursor { get { return hasRemoteCursor; } }
        volatile bool clipboardEnabled;
        public bool ClipboardEnabled { get { return clipboardEnabled; } set { clipboardEnabled = value; } }
        public const int MaxClipboardBytes = 262144;
        static readonly Encoding Latin1 = Encoding.GetEncoding(28591);
        static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
        volatile bool dragging;
        volatile int dragGesture;
        int inFlightRequests;
        long updateGeneration, watchdogGen;
        Timer pullWatchdog;
        public RfbClient(DisplayMode mode = DisplayMode.Smooth) { Mode = mode; }
        volatile bool closed;
        TcpClient client;
        NetworkStream network;
        Wire input;
        Framebuffer frame;
        volatile string sendFailure;
        public event Action Updated;
        public event Action<RemoteCursor> CursorUpdated;
        public event Action<string> ClipboardReceived;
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
                input = new Wire(network, 262144, client.Client);
                if (Progress != null) Progress(login is MacLogin ? "正在验证 Mac 账户…" : "正在验证 VNC 密码…");
                Handshake(login);
                if (Progress != null) Progress("正在接收桌面…");
                new Thread(WriteLoop) { IsBackground = true, Name = "VNC writer" }.Start();
                SendPullRequest(false);
                bool received = false;
                var batch = new UpdateBatch(Stopwatch.Frequency, LowLatency);
                Func<bool> stopWaiting = () => closed || !dragging;
                while (!closed)
                {
                    if (batch.Pending)
                    {
                        long before = Stopwatch.GetTimestamp();
                        bool more = batch.CanContinue(before, dragging) &&
                            input.WaitForDataUntil(batch.WaitUntil, stopWaiting);
                        if (batch.WaitUntil > before)
                            Interlocked.Add(ref waitTicks, Stopwatch.GetTimestamp() - before);
                        if (!more) FlushFrame(batch);
                    }
                    switch (input.Byte())
                    {
                        case 0:
                            if (Update(batch))
                            {
                                if (!received) { client.ReceiveTimeout = 0; received = true; }
                                Interlocked.Increment(ref decoded);
                            }
                            break;
                        case 150: ContinuousNotice(); break;
                        case 2: break; // Bell
                        case 3:
                            input.Take(3);
                            if (clipboardEnabled)
                            {
                                byte[] raw = input.ReadTextBytes(MaxClipboardBytes);
                                if (raw != null && ClipboardReceived != null)
                                    ClipboardReceived(DecodeClipboardBytes(raw));
                            }
                            else input.SkipText();
                            break;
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
            catch (IOException e) { reason = FormatIoFailure(e, false); }
            catch (CryptographicException) { reason = login is MacLogin
                ? "Mac 账户密钥协商失败，请检查系统加密策略和共享服务。"
                : "系统无法使用此 VNC 密码，请在 Mac 上更换独立密码。"; }
            catch (Exception) { reason = "连接失败，请核对网络和 Mac 共享设置。"; }
            finally
            {
                login.Dispose();
                if (frame != null) frame.Dispose();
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
                    client = new TcpClient(ip.AddressFamily)
                    {
                        NoDelay = true,
                        SendTimeout = 15000,
                        ReceiveTimeout = 15000,
                        ReceiveBufferSize = 524288,
                        SendBufferSize = 65536
                    };
                }
                try
                {
                    var ar = client.BeginConnect(ip, d.Port, null, null);
                    using (var wait = ar.AsyncWaitHandle)
                    {
                        if (wait.WaitOne(Math.Min(left, 4500)))
                        {
                            client.EndConnect(ar);
                            EnableKeepAlive(client.Client);
                            return;
                        }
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
            frame = new Framebuffer(input.U16(), input.U16(),
                Mode == DisplayMode.Economy ? 1 : Mode == DisplayMode.Smooth ? 2 : 4);
            input.Take(16);
            input.SkipText();
            // BGR233 is true colour on the wire. Use its byte as a local WPF palette index.
            Write(frame.Bpp == 1
                ? new byte[] { 0,0,0,0, 8,8,0,1, 0,7,0,7,0,3, 0,3,6, 0,0,0 }
                : frame.Bpp == 2
                ? new byte[] { 0,0,0,0, 16,16,0,1, 0,31,0,63,0,31, 11,5,0, 0,0,0 }
                : new byte[] { 0,0,0,0, 32,24,0,1, 0,255,0,255,0,255, 16,8,0, 0,0,0 });
            Write(Mode == DisplayMode.Compatible
                ? new byte[] { 2,0,0,4, 0,0,0,1, 0,0,0,5, 0,0,0,0, 255,255,255,33 }
                : new byte[] { 2,0,0,9,
                    0,0,0,1,          // CopyRect (1)
                    0,0,0,16,         // ZRLE (16) - preferred over raw Zlib (3-byte CPIXEL + tiles/RLE)
                    0,0,0,6,          // Zlib (6)
                    0,0,0,5,          // Hextile (5)
                    0,0,0,0,          // Raw (0)
                    255,255,255,33,   // DesktopSize (-223)
                    255,255,255,17,   // Cursor (-239)
                    255,255,255,1,    // CompressionLevel 1 (-255)
                    255,255,254,199   // ContinuousUpdates (-313)
                });
        }

        void FlushFrame(UpdateBatch batch)
        {
            batch.Clear();
            if (Updated != null && Frames.Publish(frame)) Updated();
        }

        bool Update(UpdateBatch batch)
        {
            input.Byte();
            int count = input.U16();
            long start = Stopwatch.GetTimestamp();
            bool consumed = continuous;
            bool allowPrefetch = (LowLatency && lastUpdateMs < 40) ||
                (Mode == DisplayMode.Balanced && !dragging && lastUpdateMs < 20);
            long firstHeader = 0;
            bool hasPixels = false;
            int minX = int.MaxValue, minY = int.MaxValue, maxX = 0, maxY = 0;
            for (int i = 0; i < count; i++)
            {
                int x = input.U16(), y = input.U16(), w = input.U16(), h = input.U16(), encoding = input.I32();
                if (encoding == -223)
                {
                    if (i != count - 1) throw new InvalidDataException("远端尺寸更新顺序无效。");
                    if (!batch.Pending && !hasPixels) Frames.BeforeDecode(frame);
                    batch.Reset();
                    frame.Resize(w, h);
                    if (continuous)
                    {
                        EnableContinuous();
                        Request(false);
                    }
                    else
                    {
                        lock (requestGate)
                        {
                            updateGeneration++;
                            inFlightRequests = 1;
                            CancelWatchdogLocked();
                        }
                        Request(false);
                    }
                    // Keep the last picture until actual pixels arrive for the new size.
                    return false;
                }
                if (encoding == -239)
                {
                    if (Mode == DisplayMode.Compatible)
                        throw new InvalidDataException("远端使用了未协商的编码。");
                    var cursor = RemoteCursor.Read(input, x, y, w, h, frame.Bpp);
                    hasRemoteCursor = true;
                    if (CursorUpdated != null) CursorUpdated(cursor);
                    continue;
                }
                if (Mode == DisplayMode.Compatible && (encoding == 6 || encoding == 16))
                    throw new InvalidDataException("远端使用了未协商的编码。");
                // Smooth overlaps one incremental request with the current payload on fast links.
                // On slow links or after an extra refresh, wait/absorb so requests never multiply.
                if (!consumed && allowPrefetch)
                {
                    consumed = true;
                    if (ConsumeAndNeedNextRequest()) Request(true);
                }
                if (!hasPixels)
                {
                    firstHeader = Stopwatch.GetTimestamp();
                    if (batch.StartsNextPass(x, y, w, h)) FlushFrame(batch);
                    if (!batch.Pending)
                    {
                        // Issue the next request before any potentially expensive snapshot copy.
                        Frames.BeforeDecode(frame);
                        frame.ResetDirty();
                    }
                    hasPixels = true;
                }
                frame.Decode(input, encoding, x, y, w, h);
                if (x < minX) minX = x;
                if (y < minY) minY = y;
                if (x + w > maxX) maxX = x + w;
                if (y + h > maxY) maxY = y + h;
                LastEncoding = encoding == 16 ? "ZRLE" : encoding == 6 ? "Zlib" :
                    encoding == 5 ? "Hextile" : encoding == 1 ? "CopyRect" : "Raw";
            }
            if (!consumed && ConsumeAndNeedNextRequest()) Request(true);
            if (hasPixels)
            {
                long elapsed = Stopwatch.GetTimestamp() - start;
                Interlocked.Add(ref receiveTicks, elapsed);
                lastUpdateMs = (int)Math.Min(10000L, elapsed * 1000L / Stopwatch.Frequency);
                bool full = frame.Changes.Count == 1 && frame.Changes[0].Width == frame.Width &&
                    frame.Changes[0].Height == frame.Height;
                batch.Add(Stopwatch.GetTimestamp(), dragging, minX, minY, maxX - minX, maxY - minY,
                    full, firstHeader, dragGesture);
            }
            return hasPixels;
        }

        void SendPullRequest(bool incremental)
        {
            lock (requestGate)
            {
                inFlightRequests++;
                CancelWatchdogLocked();
            }
            Request(incremental);
        }

        bool ConsumeAndNeedNextRequest()
        {
            if (continuous) return false;
            lock (requestGate)
            {
                updateGeneration++;
                if (inFlightRequests > 0) inFlightRequests--;
                if (inFlightRequests == 0)
                {
                    CancelWatchdogLocked();
                    inFlightRequests = 1;
                    return true;
                }
                // Server still has >=1 request in flight (e.g. from RequestFullRefresh).
                // Absorb this update without spawning another loop; arm a one-shot watchdog
                // in case the server coalesced both requests into one update (RFC 6143 §7.5.3).
                ArmWatchdogLocked(updateGeneration);
                return false;
            }
        }

        void ArmWatchdogLocked(long expectedGen)
        {
            watchdogGen = expectedGen;
            if (pullWatchdog == null)
                pullWatchdog = new Timer(OnPullWatchdog, null, 250, Timeout.Infinite);
            else
                pullWatchdog.Change(250, Timeout.Infinite);
        }

        void CancelWatchdogLocked()
        {
            if (pullWatchdog != null) pullWatchdog.Change(Timeout.Infinite, Timeout.Infinite);
        }

        void OnPullWatchdog(object state)
        {
            bool send = false;
            lock (requestGate)
            {
                if (closed || continuous || frame == null || updateGeneration != watchdogGen || inFlightRequests <= 0)
                    return;
                inFlightRequests = 1;
                send = true;
            }
            if (send) Request(true);
        }

        public void SetDragging(bool active, bool scheduleCleanup = false)
        {
            lock (dragGate)
            {
                if (active) dragGesture++;
                dragging = active;
            }
        }

        public void RequestFullRefresh()
        {
            Framebuffer current = frame;
            if (closed || current == null) return;
            if (continuous)
            {
                RequestRegion(false, 0, 0, current.Width, current.Height);
                return;
            }
            lock (requestGate)
            {
                if (closed || continuous || frame == null) return;
                if (inFlightRequests >= 2) return;
                current = frame;
                inFlightRequests++;
                CancelWatchdogLocked();
            }
            RequestRegion(false, 0, 0, current.Width, current.Height);
        }

        void ContinuousNotice()
        {
            // Only the first EndOfContinuousUpdates confirms support. A later
            // one stops server push, so resume pull without a negotiation loop.
            if (Mode == DisplayMode.Compatible)
                throw new InvalidDataException("远端使用了未协商的连续更新。");
            if (!continuousOffered)
            {
                continuousOffered = true;
                EnableContinuous();
            }
            else if (continuous)
            {
                continuous = false;
                lock (requestGate)
                {
                    inFlightRequests = 1;
                    CancelWatchdogLocked();
                }
                Request(true);
            }
        }

        void EnableContinuous()
        {
            int w = frame.Width, h = frame.Height;
            continuous = true;
            lock (requestGate)
            {
                inFlightRequests = 0;
                CancelWatchdogLocked();
            }
            Enqueue(new byte[] { 150, 1, 0,0,0,0,
                (byte)(w >> 8), (byte)w, (byte)(h >> 8), (byte)h });
        }

        void Request(bool incremental)
        {
            RequestRegion(incremental, 0, 0, frame.Width, frame.Height);
        }

        void RequestRegion(bool incremental, int x, int y, int w, int h)
        {
            if (w <= 0 || h <= 0) return;
            Enqueue(new byte[] { 3, (byte)(incremental ? 1 : 0),
                (byte)(x >> 8), (byte)x, (byte)(y >> 8), (byte)y,
                (byte)(w >> 8), (byte)w, (byte)(h >> 8), (byte)h });
        }

        public void Pointer(int x, int y, byte mask, bool motion = false)
        {
            Enqueue(new byte[] { 5, mask, (byte)(x >> 8), (byte)x, (byte)(y >> 8), (byte)y }, motion);
        }

        // Even a fast flick occupies a single slot in the bounded outbox.
        // One press/release pair per step, retaining any physical button state.
        static void EnableKeepAlive(Socket socket)
        {
            try
            {
                socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                byte[] config = new byte[12];
                BitConverter.GetBytes(1u).CopyTo(config, 0);
                BitConverter.GetBytes(60000u).CopyTo(config, 4);
                BitConverter.GetBytes(10000u).CopyTo(config, 8);
                socket.IOControl(IOControlCode.KeepAliveValues, config, null);
            }
            catch { }
        }

        internal const int MaxWheelSteps = 256;
        internal static byte[] WheelPacket(int x, int y, byte buttons, int steps, bool horizontal = false)
        {
            if (steps == 0 || steps < -MaxWheelSteps || steps > MaxWheelSteps)
                throw new ArgumentOutOfRangeException("steps");
            var packet = new byte[12 * Math.Abs(steps)];
            byte bit = horizontal ? (byte)(steps > 0 ? 64 : 32) : (byte)(steps > 0 ? 8 : 16);
            byte pressed = (byte)(buttons | bit);
            for (int offset = 0; offset < packet.Length; offset += 6)
            {
                packet[offset] = 5;
                packet[offset + 1] = offset % 12 == 0 ? pressed : buttons;
                packet[offset + 2] = (byte)(x >> 8);
                packet[offset + 3] = (byte)x;
                packet[offset + 4] = (byte)(y >> 8);
                packet[offset + 5] = (byte)y;
            }
            return packet;
        }

        public void Wheel(int x, int y, byte buttons, int steps)
        {
            if (steps != 0) Enqueue(WheelPacket(x, y, buttons, steps, false));
        }

        public void HorizontalWheel(int x, int y, byte buttons, int steps)
        {
            if (steps != 0) Enqueue(WheelPacket(x, y, buttons, steps, true));
        }

        public void Key(uint symbol, bool down)
        {
            Enqueue(new byte[] { 4, (byte)(down ? 1 : 0), 0,0, (byte)(symbol >> 24),
                (byte)(symbol >> 16), (byte)(symbol >> 8), (byte)symbol });
        }

        public void SendChord(params uint[] symbols)
        {
            if (symbols == null || symbols.Length == 0) return;
            for (int i = 0; i < symbols.Length; ++i) Key(symbols[i], true);
            for (int i = symbols.Length - 1; i >= 0; --i) Key(symbols[i], false);
        }

        internal static string DecodeClipboardBytes(byte[] raw)
        {
            if (raw == null || raw.Length == 0) return "";
            try { return StrictUtf8.GetString(raw); }
            catch (DecoderFallbackException) { return Latin1.GetString(raw); }
        }

        internal static byte[] EncodeClipboardPacket(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            string normalized = text.Replace("\r\n", "\n");
            bool fitsLatin1 = true;
            for (int i = 0; i < normalized.Length; ++i)
            {
                if (normalized[i] > 0xFF) { fitsLatin1 = false; break; }
            }
            byte[] payload = (fitsLatin1 ? Latin1 : Encoding.UTF8).GetBytes(normalized);
            if (payload.Length == 0 || payload.Length > MaxClipboardBytes) return null;
            byte[] packet = new byte[8 + payload.Length];
            packet[0] = 6;
            packet[4] = (byte)(payload.Length >> 24);
            packet[5] = (byte)(payload.Length >> 16);
            packet[6] = (byte)(payload.Length >> 8);
            packet[7] = (byte)payload.Length;
            Buffer.BlockCopy(payload, 0, packet, 8, payload.Length);
            return packet;
        }

        public void SendClipboard(string text)
        {
            if (closed || !clipboardEnabled) return;
            byte[] packet = EncodeClipboardPacket(text);
            if (packet != null) Enqueue(packet);
        }

        void Enqueue(byte[] data, bool motion = false)
        {
            if (closed || output.Push(data, motion)) return;
            sendFailure = "网络响应过慢，已停止会话。";
            Dispose();
        }

        static string FormatIoFailure(Exception e, bool sending)
        {
            SocketException se = e as SocketException ?? (e == null ? null : e.InnerException as SocketException);
            if (se != null)
            {
                if (se.SocketErrorCode == SocketError.TimedOut)
                    return sending ? "发送操作超时，连接可能发生拥塞或中断，请重试。" : "网络连接超时，请检查 Mac 和局域网后重试。";
                if (se.SocketErrorCode == SocketError.ConnectionReset || se.SocketErrorCode == SocketError.ConnectionAborted)
                    return "远端 Mac 主动中断了连接（" + se.SocketErrorCode + "），请检查屏幕共享状态后重试。";
                return "网络连接中断（" + se.SocketErrorCode + "），请检查网络后重试。";
            }
            return "网络连接中断或超时，请检查网络后重试。";
        }

        void WriteLoop()
        {
            try
            {
                byte[] batch = new byte[4096];
                byte[] oversized;
                int n;
                while ((n = output.Take(batch, out oversized)) != 0)
                {
                    if (oversized != null) network.Write(oversized, 0, oversized.Length);
                    else network.Write(batch, 0, n);
                }
            }
            catch (Exception e)
            {
                if (!closed && sendFailure == null) sendFailure = FormatIoFailure(e, true);
                Dispose();
            }
        }

        public void Dispose()
        {
            lock (sync)
            {
                if (closed) return;
                closed = true;
                output.Close();
                if (client != null) client.Close();
            }
            lock (dragGate)
            {
                dragging = false;
            }
            lock (requestGate)
            {
                inFlightRequests = 0;
                if (pullWatchdog != null) { pullWatchdog.Dispose(); pullWatchdog = null; }
            }
        }
    }
}
