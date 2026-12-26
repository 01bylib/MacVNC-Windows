using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security;
using System.Security.Cryptography;
using System.Text;

namespace MacVNC
{
    // Opt-in local credential storage encrypted with Windows DPAPI (CurrentUser scope).
    // Stored separately from devices.json so endpoints never mix with secrets.
    internal sealed class CredentialVault
    {
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("MacVNC.CredentialVault.v1");
        readonly string path;
        readonly DataContractJsonSerializer json = new DataContractJsonSerializer(typeof(List<VaultEntry>));

        [DataContract]
        sealed class VaultEntry
        {
            [DataMember] public string Key;
            [DataMember] public string Username;
            [DataMember] public string Secret;
        }

        public CredentialVault(string path) { this.path = path; }

        public static string KeyFor(string address, bool legacy)
        {
            return (address ?? "").Trim().ToLowerInvariant() + (legacy ? "|vnc" : "|mac");
        }

        public bool TryLoad(string address, bool legacy, out string username, out SecureString secret)
        {
            username = "";
            secret = null;
            string key = KeyFor(address, legacy);
            List<VaultEntry> entries = ReadAll();
            VaultEntry match = entries.Find(e => e != null && string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase));
            if (match == null || string.IsNullOrEmpty(match.Secret)) return false;
            username = match.Username ?? "";
            secret = ToSecureString(match.Secret);
            return true;
        }

        public bool HasAny(string address)
        {
            string macKey = KeyFor(address, false), vncKey = KeyFor(address, true);
            List<VaultEntry> entries = ReadAll();
            return entries.Exists(e => e != null &&
                (string.Equals(e.Key, macKey, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(e.Key, vncKey, StringComparison.OrdinalIgnoreCase)));
        }

        public void Save(string address, bool legacy, string username, SecureString secret)
        {
            if (secret == null || secret.Length == 0) return;
            string key = KeyFor(address, legacy);
            string plain = FromSecureString(secret);
            WithLock(() =>
            {
                List<VaultEntry> entries = ReadAll();
                entries.RemoveAll(e => e == null || string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase));
                entries.Insert(0, new VaultEntry { Key = key, Username = legacy ? "" : (username ?? "").Trim(), Secret = plain });
                if (entries.Count > 200) entries.RemoveRange(200, entries.Count - 200);
                WriteAll(entries);
            });
        }

        public void Remove(string address, bool legacy)
        {
            if (!File.Exists(path)) return;
            string key = KeyFor(address, legacy);
            WithLock(() =>
            {
                List<VaultEntry> entries = ReadAll();
                if (entries.RemoveAll(e => e == null || string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase)) > 0)
                    WriteAll(entries);
            });
        }

        public void RemoveAll(string address)
        {
            if (!File.Exists(path)) return;
            string macKey = KeyFor(address, false), vncKey = KeyFor(address, true);
            WithLock(() =>
            {
                List<VaultEntry> entries = ReadAll();
                int removed = entries.RemoveAll(e => e == null ||
                    string.Equals(e.Key, macKey, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(e.Key, vncKey, StringComparison.OrdinalIgnoreCase));
                if (removed > 0) WriteAll(entries);
            });
        }

        void WithLock(Action action)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            using (var lease = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.Write,
                FileShare.None, 1, FileOptions.DeleteOnClose))
            {
                action();
            }
        }

        List<VaultEntry> ReadAll()
        {
            if (!File.Exists(path)) return new List<VaultEntry>();
            byte[] encrypted;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                if (file.Length == 0 || file.Length > 2097152) return new List<VaultEntry>();
                encrypted = new byte[file.Length];
                int offset = 0;
                while (offset < encrypted.Length)
                {
                    int n = file.Read(encrypted, offset, encrypted.Length - offset);
                    if (n <= 0) break;
                    offset += n;
                }
            }
            byte[] plain = null;
            try
            {
                plain = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
                using (var mem = new MemoryStream(plain, false))
                {
                    var loaded = (List<VaultEntry>)json.ReadObject(mem);
                    return loaded ?? new List<VaultEntry>();
                }
            }
            catch { return new List<VaultEntry>(); }
            finally { if (plain != null) Array.Clear(plain, 0, plain.Length); }
        }

        void WriteAll(List<VaultEntry> entries)
        {
            if (entries.Count == 0)
            {
                if (File.Exists(path)) File.Delete(path);
                return;
            }
            byte[] plain = null;
            try
            {
                using (var mem = new MemoryStream())
                {
                    json.WriteObject(mem, entries);
                    plain = mem.ToArray();
                }
                byte[] encrypted = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllBytes(temp, encrypted);
                    if (File.Exists(path)) File.Replace(temp, path, null);
                    else File.Move(temp, path);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            finally { if (plain != null) Array.Clear(plain, 0, plain.Length); }
        }

        static SecureString ToSecureString(string text)
        {
            var secure = new SecureString();
            for (int i = 0; i < text.Length; ++i) secure.AppendChar(text[i]);
            secure.MakeReadOnly();
            return secure;
        }

        internal static string FromSecureString(SecureString secret)
        {
            IntPtr ptr = IntPtr.Zero;
            try
            {
                ptr = Marshal.SecureStringToGlobalAllocUnicode(secret);
                return Marshal.PtrToStringUni(ptr) ?? "";
            }
            finally
            {
                if (ptr != IntPtr.Zero) Marshal.ZeroFreeGlobalAllocUnicode(ptr);
            }
        }
    }

    // Holds session credentials strictly in memory while connected so the user can
    // switch display modes without re-entering a password. Disposed immediately on disconnect.
    internal sealed class SessionAuth : IDisposable
    {
        public readonly Device Device;
        public readonly bool Legacy;
        public readonly string Username;
        public readonly bool SaveDevice;
        public readonly bool SaveSecret;
        SecureString secret;

        public SessionAuth(Device device, bool legacy, string username, SecureString secret,
            bool saveDevice, bool saveSecret)
        {
            Device = device;
            Legacy = legacy;
            Username = username ?? "";
            this.secret = secret.Copy();
            SaveDevice = saveDevice;
            SaveSecret = saveSecret;
        }

        public Login CreateLogin()
        {
            if (secret == null) throw new ObjectDisposedException("SessionAuth");
            return Legacy ? (Login)new VncLogin(secret) : new MacLogin(Username, secret);
        }

        public void SaveTo(CredentialVault vault)
        {
            if (vault == null || secret == null) return;
            if (SaveSecret) vault.Save(Device.Address, Legacy, Username, secret);
            else vault.Remove(Device.Address, Legacy);
        }

        public void Dispose()
        {
            if (secret != null) { secret.Dispose(); secret = null; }
        }
    }
}
