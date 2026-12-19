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
            lock (messages)
            {
                while (!closed && count == 0) Monitor.Wait(messages);
                if (closed) return 0;
                int bytes = 0;
                while (count > 0)
                {
                    byte[] packet = messages[start];
                    if (packet.Length > buffer.Length - bytes) break;
                    Buffer.BlockCopy(packet, 0, buffer, bytes, packet.Length);
                    bytes += packet.Length;
                    messages[start] = null;
                    start = (start+1) % messages.Length;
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
}
