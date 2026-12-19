using System;
using System.IO;
using System.Net;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace MacVNC
{
    [DataContract]
    internal sealed class Device
    {
        [DataMember] public string Host;
        [DataMember] public int Port;
        [DataMember] public string Name;
        [DataMember] public bool ReadOnly;

        public string Address
        {
            get { return (Host.Contains(":") ? "[" + Host + "]" : Host) + ":" + Port; }
        }

        public static Device Parse(string host, string port, string name, bool readOnly)
        {
            host = (host ?? "").Trim();
            if (host.StartsWith("[") && host.EndsWith("]"))
                host = host.Substring(1, host.Length - 2);
            IPAddress ip;
            if (IPAddress.TryParse(host, out ip))
                host = ip.ToString();
            else if (host.Length > 253 || Uri.CheckHostName(host) != UriHostNameType.Dns)
                throw new ArgumentException("请输入 IP 地址或主机名，例如 mac-mini.local。");
            int number;
            if (!int.TryParse(port.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out number) ||
                number < 1 || number > 65535)
                throw new ArgumentException("端口必须是 1 到 65535 之间的整数。");
            name = (name ?? "").Trim();
            return new Device { Host = host, Port = number, ReadOnly = readOnly,
                Name = name.Length == 0 ? host : name };
        }
    }

    internal sealed class AddressBook
    {
        readonly string path;
        readonly DataContractJsonSerializer json = new DataContractJsonSerializer(typeof(List<Device>));
        public List<Device> Items { get; private set; }

        public AddressBook(string path)
        {
            this.path = path;
            Items = new List<Device>();
            if (!File.Exists(path)) return;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                if (file.Length > 1048576) throw new InvalidDataException();
                var saved = (List<Device>)json.ReadObject(file);
                if (saved == null || saved.Count > 200) throw new InvalidDataException();
                foreach (Device d in saved)
                {
                    if (d == null) throw new InvalidDataException();
                    Items.Add(Device.Parse(d.Host, d.Port.ToString(), d.Name, d.ReadOnly));
                }
            }
        }

        public Device Find(Device d)
        {
            return Items.Find(i => string.Equals(i.Address, d.Address, StringComparison.OrdinalIgnoreCase));
        }

        public void Update(Device old, Device value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (var lease = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.Write,
                FileShare.None, 1, FileOptions.DeleteOnClose))
            {
                var latest = new AddressBook(path);
                latest.Commit(old, value);
                Items = latest.Items;
            }
        }

        public void Refresh()
        {
            Items = new AddressBook(path).Items;
        }

        void Commit(Device old, Device value)
        {
            var list = new List<Device>(Items);
            if (old != null)
            {
                Device current = Find(old);
                if (current == null || current.Name != old.Name || current.ReadOnly != old.ReadOnly)
                    throw new ArgumentException("这台设备已在其他窗口更改，请重新打开设备列表。");
                list.Remove(current);
            }
            if (value != null)
            {
                if (list.Contains(Find(value))) throw new ArgumentException("这个地址已保存在设备列表中。");
                if (list.Count >= 200) throw new ArgumentException("已保存 200 台设备，请先移除不再使用的地址。");
                list.Insert(0, value);
            }
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var file = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    json.WriteObject(file, list);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
                Items = list;
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
