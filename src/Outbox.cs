using System;
using System.Threading;

namespace MacVNC
{
    // A bounded FIFO. Only replace a still-unsent move. Clicks, wheel edges, requests
    // and keys form barriers so movement can never cross a button or key transition.
    internal sealed class Outbox
    {
        readonly byte[][] messages = new byte[512][];
        int start, count;
        bool lastWasMotion, closed;

        public bool Push(byte[] packet, bool motion = false)
        {
            lock (messages)
            {
                if (closed) return false;
                int next = (start + count) % messages.Length;
                if (motion && lastWasMotion && count > 0)
                {
                    int last = (next + messages.Length - 1) % messages.Length;
                    if (messages[last][1] == packet[1])
                    {
                        messages[last] = packet;
                        return true;
                    }
                }
                if (count == messages.Length) return false;
                messages[next] = packet;
                lastWasMotion = motion;
                count++;
                Monitor.Pulse(messages);
                return true;
            }
        }

        public int Take(byte[] buffer)
        {
            byte[] oversized;
            return Take(buffer, out oversized);
        }

        public int Take(byte[] buffer, out byte[] oversized)
        {
            oversized = null;
            lock (messages)
            {
                while (!closed && count == 0) Monitor.Wait(messages);
                if (closed) return 0;
                if (messages[start].Length > buffer.Length)
                {
                    oversized = messages[start];
                    messages[start] = null;
                    start = (start + 1) % messages.Length;
                    count--;
                    return oversized.Length;
                }
                int bytes = 0;
                while (count > 0)
                {
                    byte[] packet = messages[start];
                    if (packet.Length > buffer.Length - bytes) break;
                    Buffer.BlockCopy(packet, 0, buffer, bytes, packet.Length);
                    bytes += packet.Length;
                    messages[start] = null;
                    start = (start + 1) % messages.Length;
                    count--;
                }
                return bytes;
            }
        }

        public void Close()
        {
            lock (messages)
            {
                closed = true;
                Monitor.PulseAll(messages);
            }
        }
    }

    // WPF wheel deltas can be fractions or multiples of one 120-unit detent.
    // Carry the fraction, without delaying the first step after a reversal.
    internal sealed class WheelInput
    {
        const int Detent = 120;
        static readonly int[] Multipliers = { 1, 2, 4, 6, 8 };
        int index = 2, remainder;
        public int Speed { get { return Multipliers[index]; } }

        public void Cycle()
        {
            index = (index + 1) % Multipliers.Length;
            Reset();
        }

        public void Reset() { remainder = 0; }

        public int Add(int delta)
        {
            if (delta == 0) return 0;
            if ((delta < 0) != (remainder < 0)) remainder = 0;
            long scaled = (long)delta * Speed + remainder;
            remainder = (int)(scaled % Detent);
            return (int)Math.Max(-RfbClient.MaxWheelSteps, Math.Min(RfbClient.MaxWheelSteps, scaled / Detent));
        }
    }

    // Leading + trailing edge rate limiter for pointer moves.
    // The first move goes out immediately (0 ms latency). High-frequency intermediate
    // moves during hover or drag coalesce into one packet per interval, while clicks,
    // releases, wheel ticks and keys flush any pending position first.
    internal sealed class PointerThrottle
    {
        readonly long ticksPerSecond;
        readonly long defaultInterval;
        long lastSent;
        bool hasSent, pending;
        int pendingX, pendingY;
        byte lastButtons, pendingButtons;

        public PointerThrottle(long ticksPerSecond, int intervalMs = 12)
        {
            this.ticksPerSecond = Math.Max(1L, ticksPerSecond);
            defaultInterval = Math.Max(1L, this.ticksPerSecond * intervalMs / 1000);
        }

        public bool HasPending { get { return pending; } }

        long IntervalTicks(int intervalMs)
        {
            if (intervalMs <= 0) return defaultInterval;
            return Math.Max(1L, ticksPerSecond * intervalMs / 1000);
        }

        public bool Move(long now, int x, int y, byte buttons, out long delayTicks, int intervalMs = 0)
        {
            long interval = IntervalTicks(intervalMs);
            if (!hasSent || now - lastSent >= interval || buttons != lastButtons || (pending && pendingButtons != buttons))
            {
                hasSent = true;
                lastSent = now;
                lastButtons = buttons;
                pending = false;
                delayTicks = 0;
                return true;
            }
            pending = true;
            pendingX = x;
            pendingY = y;
            pendingButtons = buttons;
            delayTicks = Math.Max(1L, interval - (now - lastSent));
            return false;
        }

        public bool TryFlush(long now, bool force, out int x, out int y, out byte buttons, int intervalMs = 0)
        {
            long interval = IntervalTicks(intervalMs);
            if (!pending || (!force && now - lastSent < interval))
            {
                x = y = 0;
                buttons = 0;
                return false;
            }
            pending = false;
            hasSent = true;
            lastSent = now;
            lastButtons = pendingButtons;
            x = pendingX;
            y = pendingY;
            buttons = pendingButtons;
            return true;
        }

        public void Reset()
        {
            hasSent = false;
            pending = false;
            lastSent = 0;
            lastButtons = 0;
        }
    }
}
