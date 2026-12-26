using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace MacVNC
{
    internal sealed class DiscoveredMac
    {
        public readonly string Name;
        public readonly string Host;
        public readonly string Address;
        public readonly int Port;

        public DiscoveredMac(string name, string host, string address, int port)
        {
            Name = name;
            Host = host;
            Address = address;
            Port = port;
        }

        public string Endpoint
        {
            get
            {
                string target = string.IsNullOrEmpty(Address) ? Host : Address;
                return target.Contains(":") ? "[" + target + "]:" + Port : target + ":" + Port;
            }
        }
    }

    // Minimal zero-dependency RFC 6762 / 6763 one-shot mDNS querier for _rfb._tcp.local.
    // Requests unicast responses (QU bit) from ephemeral ports across all active IPv4 LAN
    // interfaces so it never conflicts with port 5353 or gets swallowed by virtual adapters.
    internal sealed class LanDiscovery
    {
        public const string ServiceType = "_rfb._tcp.local";
        static readonly IPAddress MulticastV4 = IPAddress.Parse("224.0.0.251");
        const int MdnsPort = 5353;

        readonly Dictionary<string, string> instances = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, SrvRecord> services = new Dictionary<string, SrvRecord>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> ipv4 = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> ipv6 = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        struct SrvRecord
        {
            public string Target;
            public int Port;
        }

        public static byte[] BuildQuery(string name, ushort qtype, bool unicastResponse = true)
        {
            var buf = new List<byte>(64);
            // Header: ID=0, Flags=0, QDCOUNT=1, AN=0, NS=0, AR=0
            buf.AddRange(new byte[] { 0,0, 0,0, 0,1, 0,0, 0,0, 0,0 });
            foreach (string rawLabel in name.Trim('.').Split('.'))
            {
                if (rawLabel.Length == 0) continue;
                byte[] bytes = Encoding.UTF8.GetBytes(rawLabel);
                if (bytes.Length > 63) throw new ArgumentException("DNS label too long");
                buf.Add((byte)bytes.Length);
                buf.AddRange(bytes);
            }
            buf.Add(0);
            buf.Add((byte)(qtype >> 8));
            buf.Add((byte)qtype);
            ushort qclass = unicastResponse ? (ushort)0x8001 : (ushort)0x0001;
            buf.Add((byte)(qclass >> 8));
            buf.Add((byte)qclass);
            return buf.ToArray();
        }

        public bool ParseResponse(byte[] packet, int length)
        {
            if (packet == null || length < 12 || length > packet.Length) return false;
            ushort flags = U16(packet, 2);
            if ((flags & 0x8000) == 0) return false; // Must be a DNS response.
            int qd = U16(packet, 4);
            int an = U16(packet, 6);
            int ns = U16(packet, 8);
            int ar = U16(packet, 10);
            int totalRecords = an + ns + ar;
            if (qd > 64 || totalRecords > 256) return false;

            int pos = 12;
            for (int i = 0; i < qd; ++i)
            {
                if (ReadName(packet, length, ref pos) == null || pos + 4 > length) return false;
                pos += 4;
            }

            bool added = false;
            for (int i = 0; i < totalRecords; ++i)
            {
                string rrName = ReadName(packet, length, ref pos);
                if (rrName == null || pos + 10 > length) break;
                ushort type = U16(packet, pos);
                // skip class (2) and ttl (4)
                ushort rdlen = U16(packet, pos + 8);
                pos += 10;
                if (pos + rdlen > length) break;
                int rdataStart = pos;
                int rdataEnd = pos + rdlen;

                if (type == 12 && rrName.Equals(ServiceType, StringComparison.OrdinalIgnoreCase))
                {
                    int p = rdataStart;
                    string instance = ReadName(packet, length, ref p);
                    if (!string.IsNullOrEmpty(instance))
                    {
                        instances[instance] = ExtractDisplayName(instance);
                        added = true;
                    }
                }
                else if (type == 33 && rdlen >= 6) // SRV
                {
                    int port = U16(packet, rdataStart + 4);
                    int p = rdataStart + 6;
                    string target = ReadName(packet, length, ref p);
                    if (!string.IsNullOrEmpty(target) && port >= 1 && port <= 65535)
                    {
                        services[rrName] = new SrvRecord { Target = target, Port = port };
                        if (rrName.EndsWith("." + ServiceType, StringComparison.OrdinalIgnoreCase) &&
                            !instances.ContainsKey(rrName))
                        {
                            instances[rrName] = ExtractDisplayName(rrName);
                        }
                        added = true;
                    }
                }
                else if (type == 1 && rdlen == 4) // A
                {
                    var ip = new IPAddress(new byte[]
                    {
                        packet[rdataStart], packet[rdataStart + 1],
                        packet[rdataStart + 2], packet[rdataStart + 3]
                    });
                    string text = ip.ToString();
                    // Prefer routable LAN IPv4 over APIPA link-local (169.254.x.x).
                    if (!ipv4.ContainsKey(rrName) || !text.StartsWith("169.254."))
                        ipv4[rrName] = text;
                    added = true;
                }
                else if (type == 28 && rdlen == 16) // AAAA
                {
                    var raw = new byte[16];
                    Buffer.BlockCopy(packet, rdataStart, raw, 0, 16);
                    var ip = new IPAddress(raw);
                    if (!ip.IsIPv6LinkLocal && !ipv6.ContainsKey(rrName))
                        ipv6[rrName] = ip.ToString();
                    added = true;
                }
                pos = rdataEnd;
            }
            return added;
        }

        public List<DiscoveredMac> Snapshot()
        {
            var results = new List<DiscoveredMac>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in instances)
            {
                string instance = pair.Key;
                string display = pair.Value;
                SrvRecord srv;
                string host = "";
                int port = 5900;
                if (services.TryGetValue(instance, out srv))
                {
                    host = srv.Target;
                    port = srv.Port;
                }
                string address = "";
                if (!string.IsNullOrEmpty(host))
                {
                    if (!ipv4.TryGetValue(host, out address))
                        ipv6.TryGetValue(host, out address);
                }
                string target = string.IsNullOrEmpty(address) ? host : address;
                if (string.IsNullOrEmpty(target)) continue;
                string key = target + ":" + port;
                if (!seen.Add(key)) continue;
                results.Add(new DiscoveredMac(display, host, address, port));
            }
            results.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
            return results;
        }

        public List<string> UnresolvedHosts()
        {
            var missing = new List<string>();
            foreach (var srv in services.Values)
            {
                if (!string.IsNullOrEmpty(srv.Target) && !ipv4.ContainsKey(srv.Target))
                    missing.Add(srv.Target);
            }
            return missing;
        }

        public List<string> UnresolvedServices()
        {
            var missing = new List<string>();
            foreach (var instance in instances.Keys)
            {
                if (!services.ContainsKey(instance)) missing.Add(instance);
            }
            return missing;
        }

        public static List<DiscoveredMac> Scan(int timeoutMs = 1500, Func<bool> cancelled = null)
        {
            var collector = new LanDiscovery();
            var sockets = new List<Socket>();
            try
            {
                var locals = GetLanAddresses();
                var target = new IPEndPoint(MulticastV4, MdnsPort);
                byte[] ptrQuery = BuildQuery(ServiceType, 12, true);

                foreach (IPAddress local in locals)
                {
                    try
                    {
                        var sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                        sock.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
                        sock.Bind(new IPEndPoint(local, 0));
                        sock.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, local.GetAddressBytes());
                        sock.SendTo(ptrQuery, target);
                        sockets.Add(sock);
                    }
                    catch { }
                }

                if (sockets.Count == 0) return collector.Snapshot();

                var queriedFollowUp = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                byte[] buffer = new byte[4096];
                var timer = Stopwatch.StartNew();
                bool resent = false;

                while (timer.ElapsedMilliseconds < timeoutMs && (cancelled == null || !cancelled()))
                {
                    if (!resent && timer.ElapsedMilliseconds >= 450)
                    {
                        resent = true;
                        foreach (var sock in sockets)
                        {
                            try { sock.SendTo(ptrQuery, target); } catch { }
                        }
                    }

                    var readList = new List<Socket>(sockets);
                    try { Socket.Select(readList, null, null, 80000); }
                    catch { break; }

                    foreach (var sock in readList)
                    {
                        try
                        {
                            EndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                            int n = sock.ReceiveFrom(buffer, ref remote);
                            if (n > 0 && collector.ParseResponse(buffer, n))
                            {
                                // Follow up on any PTR missing SRV or SRV missing IPv4 A record.
                                foreach (string svc in collector.UnresolvedServices())
                                {
                                    if (!queriedFollowUp.Add("SRV:" + svc)) continue;
                                    byte[] q = BuildQuery(svc, 33, true);
                                    try { sock.SendTo(q, target); } catch { }
                                }
                                foreach (string host in collector.UnresolvedHosts())
                                {
                                    if (!queriedFollowUp.Add("A:" + host)) continue;
                                    byte[] q = BuildQuery(host, 1, true);
                                    try { sock.SendTo(q, target); } catch { }
                                }
                            }
                        }
                        catch { }
                    }
                }
            }
            finally
            {
                foreach (var sock in sockets)
                {
                    try { sock.Close(); } catch { }
                }
            }
            return collector.Snapshot();
        }

        static List<IPAddress> GetLanAddresses()
        {
            var list = new List<IPAddress>();
            try
            {
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up ||
                        nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        !nic.SupportsMulticast)
                        continue;
                    var props = nic.GetIPProperties();
                    foreach (UnicastIPAddressInformation uni in props.UnicastAddresses)
                    {
                        if (uni.Address.AddressFamily == AddressFamily.InterNetwork &&
                            !IPAddress.IsLoopback(uni.Address))
                        {
                            list.Add(uni.Address);
                        }
                    }
                }
            }
            catch { }
            if (list.Count == 0) list.Add(IPAddress.Any);
            return list;
        }

        static ushort U16(byte[] b, int o) { return (ushort)((b[o] << 8) | b[o + 1]); }

        static string ReadName(byte[] buf, int length, ref int pos)
        {
            var sb = new StringBuilder();
            int cursor = pos;
            bool jumped = false;
            int jumps = 0;
            while (true)
            {
                if (cursor >= length) return null;
                byte len = buf[cursor];
                if (len == 0)
                {
                    if (!jumped) pos = cursor + 1;
                    return sb.ToString();
                }
                if ((len & 0xC0) == 0xC0)
                {
                    if (cursor + 1 >= length) return null;
                    int target = ((len & 0x3F) << 8) | buf[cursor + 1];
                    if (target >= length || ++jumps > 16) return null;
                    if (!jumped) { pos = cursor + 2; jumped = true; }
                    cursor = target;
                    continue;
                }
                if ((len & 0xC0) != 0) return null;
                cursor++;
                if (cursor + len > length) return null;
                if (sb.Length > 0) sb.Append('.');
                string label = Encoding.UTF8.GetString(buf, cursor, len);
                sb.Append(label);
                if (sb.Length > 512) return null;
                cursor += len;
            }
        }

        static string ExtractDisplayName(string instance)
        {
            string suffix = "." + ServiceType;
            string name = instance.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                ? instance.Substring(0, instance.Length - suffix.Length)
                : instance;
            return string.IsNullOrWhiteSpace(name) ? instance : name;
        }
    }
}
