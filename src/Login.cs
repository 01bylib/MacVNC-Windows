using System;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;

namespace MacVNC
{
    internal abstract class Login : IDisposable
    {
        public abstract byte Type { get; }
        public abstract byte[] Answer(Wire wire);
        public abstract void Dispose();
    }

    internal sealed class MacLogin : Login
    {
        static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        readonly string user;
        SecureString password;
        public override byte Type { get { return 30; } }

        public MacLogin(string username, SecureString value)
        {
            user = (username ?? "").Trim();
            if (user.Length == 0 || user.IndexOf('\0') >= 0)
                throw new ArgumentException("请输入目标 Mac 的用户名。");
            if (Utf8.GetByteCount(user) > 63)
                throw new ArgumentException("用户名超过 63 个 UTF-8 字节，请使用 Mac 账户短名称。");
            if (value.Length == 0) throw new ArgumentException("请输入 Mac 登录密码。");
            CopyPassword(value, null);
            password = value.Copy();
            password.MakeReadOnly();
        }

        // Each field in Apple's 128-byte record is NUL-terminated. Never truncate a credential.
        static void CopyPassword(SecureString value, byte[] target)
        {
            char[] chars = new char[value.Length];
            IntPtr ptr = Marshal.SecureStringToGlobalAllocUnicode(value);
            try
            {
                Marshal.Copy(ptr, chars, 0, chars.Length);
                if (Array.IndexOf(chars, '\0') >= 0 || Utf8.GetByteCount(chars) > 63)
                    throw new ArgumentException("Mac 密码最多可用 63 个 UTF-8 字节，且不能包含空字符。");
                if (target != null)
                {
                    int length = Utf8.GetBytes(chars, 0, chars.Length, target, 64);
                    target[64 + length] = 0;
                }
            }
            finally
            {
                Array.Clear(chars, 0, chars.Length);
                Marshal.ZeroFreeGlobalAllocUnicode(ptr);
            }
        }

        public override byte[] Answer(Wire wire)
        {
            byte[] publicKey;
            byte[] credentials = new byte[128];
            byte[] key = AppleKeyAgreement.Derive(wire, out publicKey);
            try
            {
                using (var random = RandomNumberGenerator.Create()) random.GetBytes(credentials);
                int bytes = Utf8.GetBytes(user, 0, user.Length, credentials, 0);
                credentials[bytes] = 0;
                CopyPassword(password, credentials);
                byte[] packet = new byte[128 + publicKey.Length];
                using (var aes = Aes.Create())
                {
                    // Type 30 specifies an AES-128 ECB credential record with no extra padding.
                    aes.Mode = CipherMode.ECB;
                    aes.Padding = PaddingMode.None;
                    using (var cipher = aes.CreateEncryptor(key, new byte[16]))
                    {
                        var encrypted = cipher.TransformFinalBlock(credentials, 0, credentials.Length);
                        Buffer.BlockCopy(encrypted, 0, packet, 0, 128);
                        Array.Clear(encrypted, 0, encrypted.Length);
                    }
                }
                Buffer.BlockCopy(publicKey, 0, packet, 128, publicKey.Length);
                return packet;
            }
            finally
            {
                Array.Clear(credentials, 0, credentials.Length);
                Array.Clear(key, 0, key.Length);
            }
        }

        public override void Dispose()
        {
            if (password != null) { password.Dispose(); password = null; }
        }
    }

    internal sealed class VncLogin : Login
    {
        readonly byte[] key;
        public override byte Type { get { return 2; } }
        public VncLogin(SecureString secret) { key = PasswordKey(secret); }

        static byte[] PasswordKey(SecureString password)
        {
            if (password.Length < 1 || password.Length > 8)
                throw new ArgumentException("请输入 1 至 8 位 VNC 专用密码。");
            byte[] key = new byte[8];
            IntPtr chars = Marshal.SecureStringToGlobalAllocUnicode(password);
            try
            {
                for (int i = 0; i < password.Length; i++)
                {
                    int b = Marshal.ReadInt16(chars, i * 2);
                    if (b < 32 || b > 126)
                        throw new ArgumentException("请使用英文字母、数字或半角符号设置 VNC 密码。");
                    for (int j = 0; j < 8; j++)
                        key[i] |= (byte)(((b >> j) & 1) << (7 - j));
                }
                return key;
            }
            catch { Array.Clear(key, 0, key.Length); throw; }
            finally { Marshal.ZeroFreeGlobalAllocUnicode(chars); }
        }

        public override byte[] Answer(Wire wire)
        {
            byte[] challenge = wire.Take(16);
            using (DES des = DES.Create())
            {
                des.Mode = CipherMode.ECB;
                des.Padding = PaddingMode.None;
                using (var transform = des.CreateEncryptor(key, null))
                    return transform.TransformFinalBlock(challenge, 0, 16);
            }
        }
        public override void Dispose() { Array.Clear(key, 0, key.Length); }
    }
}
