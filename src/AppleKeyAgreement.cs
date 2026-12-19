using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace MacVNC
{
    // RFB security type 30. CNG owns the ephemeral private key throughout.
    internal static class AppleKeyAgreement
    {
        const string Library = "bcrypt.dll";
        const string PublicBlob = "DHPUBLICBLOB";
        const int ParametersMagic = 0x4d504844;
        const int PublicMagic = 0x42504844;

        [DllImport(Library, ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern int BCryptOpenAlgorithmProvider(out IntPtr provider, string name, string implementation, int flags);
        [DllImport(Library)]
        static extern int BCryptGenerateKeyPair(IntPtr provider, out IntPtr key, int bits, int flags);
        [DllImport(Library, ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern int BCryptSetProperty(IntPtr key, string property, byte[] data, int size, int flags);
        [DllImport(Library)]
        static extern int BCryptFinalizeKeyPair(IntPtr key, int flags);
        [DllImport(Library, ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern int BCryptImportKeyPair(IntPtr provider, IntPtr wrappingKey, string format, out IntPtr key,
            byte[] blob, int size, int flags);
        [DllImport(Library, ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern int BCryptExportKey(IntPtr key, IntPtr wrappingKey, string format, [Out] byte[] output,
            int size, out int written, int flags);
        [DllImport(Library)]
        static extern int BCryptSecretAgreement(IntPtr local, IntPtr remote, out IntPtr secret, int flags);
        [DllImport(Library, ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern int BCryptDeriveKey(IntPtr secret, string kdf, IntPtr parameters, [Out] byte[] data, int size,
            out int written, int flags);
        [DllImport(Library)] static extern int BCryptDestroySecret(IntPtr secret);
        [DllImport(Library)] static extern int BCryptDestroyKey(IntPtr key);
        [DllImport(Library)] static extern int BCryptCloseAlgorithmProvider(IntPtr provider, int flags);

        static void Check(int status)
        {
            if (status != 0) throw new CryptographicException(status);
        }

        static void PutInt(byte[] buffer, int offset, int number)
        {
            Buffer.BlockCopy(BitConverter.GetBytes(number), 0, buffer, offset, 4);
        }

        // Compare unsigned, big-endian public values before handing them to the OS provider.
        static bool ValidPublic(byte[] peer, byte[] modulus)
        {
            int last = peer.Length - 1;
            bool aboveOne = peer[last] > 1;
            for (int i = 0; i < last; ++i) aboveOne |= peer[i] != 0;
            if (!aboveOne) return false;
            for (int i = 0; i < last; ++i)
                if (peer[i] != modulus[i]) return peer[i] < modulus[i];
            return peer[last] < modulus[last] - 1;
        }

        internal static byte[] Derive(Wire wire, out byte[] clientPublic)
        {
            int generator = wire.U16(), n = wire.U16();
            if (generator < 2 || n < 64 || n > 512 || n % 8 != 0)
                throw new InvalidDataException("Mac 账户认证参数不受支持，请确认屏幕共享服务和端口。");
            byte[] modulus = wire.Take(n), remote = wire.Take(n);
            if (modulus[0] == 0 || (modulus[n - 1] & 1) == 0 || !ValidPublic(remote, modulus))
                throw new InvalidDataException("Mac 账户认证参数无效，已停止连接。");

            // BCRYPT_DH_PARAMETER_HEADER, followed by two fixed-width network-order values.
            byte[] parameters = new byte[12 + 2 * n];
            PutInt(parameters, 0, parameters.Length);
            PutInt(parameters, 4, ParametersMagic);
            PutInt(parameters, 8, n);
            Buffer.BlockCopy(modulus, 0, parameters, 12, n);
            parameters[parameters.Length - 2] = (byte)(generator >> 8);
            parameters[parameters.Length - 1] = (byte)generator;
            byte[] blob = new byte[8 + 3 * n];
            PutInt(blob, 0, PublicMagic);
            PutInt(blob, 4, n);
            Buffer.BlockCopy(parameters, 12, blob, 8, n * 2);
            Buffer.BlockCopy(remote, 0, blob, 8 + 2 * n, n);

            IntPtr alg = IntPtr.Zero, pair = IntPtr.Zero, peer = IntPtr.Zero, agreement = IntPtr.Zero;
            byte[] shared = new byte[n];
            try
            {
                Check(BCryptOpenAlgorithmProvider(out alg, "DH", null, 0));
                Check(BCryptImportKeyPair(alg, IntPtr.Zero, PublicBlob, out peer, blob, blob.Length, 0));
                Check(BCryptGenerateKeyPair(alg, out pair, n * 8, 0));
                Check(BCryptSetProperty(pair, "DHParameters", parameters, parameters.Length, 0));
                Check(BCryptFinalizeKeyPair(pair, 0));
                int written;
                Check(BCryptExportKey(pair, IntPtr.Zero, PublicBlob, blob, blob.Length, out written, 0));
                if (written != blob.Length) throw new CryptographicException();
                clientPublic = new byte[n];
                Buffer.BlockCopy(blob, 8 + 2 * n, clientPublic, 0, n);

                Check(BCryptSecretAgreement(pair, peer, out agreement, 0));
                // BCRYPT_KDF_RAW_SECRET is little endian. ARD hashes a fixed-width big-endian buffer.
                Check(BCryptDeriveKey(agreement, "TRUNCATE", IntPtr.Zero, shared, n, out written, 0));
                if (written != n) throw new CryptographicException();
                Array.Reverse(shared);
                if (!ValidPublic(shared, modulus)) throw new CryptographicException();
                using (var digest = MD5.Create()) return digest.ComputeHash(shared);
            }
            finally
            {
                Array.Clear(shared, 0, shared.Length);
                if (agreement != IntPtr.Zero) BCryptDestroySecret(agreement);
                if (peer != IntPtr.Zero) BCryptDestroyKey(peer);
                if (pair != IntPtr.Zero) BCryptDestroyKey(pair);
                if (alg != IntPtr.Zero) BCryptCloseAlgorithmProvider(alg, 0);
            }
        }
    }
}
