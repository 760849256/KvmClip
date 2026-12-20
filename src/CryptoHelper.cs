using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace KvmClip
{
    public sealed class KeyMaterial
    {
        public byte[] EncKey { get; private set; }
        public byte[] MacKey { get; private set; }

        private static readonly byte[] AppSalt = Encoding.UTF8.GetBytes("KvmClip.LAN.v1.Salt.2026");

        private KeyMaterial(byte[] encKey, byte[] macKey)
        {
            EncKey = encKey;
            MacKey = macKey;
        }

        public static KeyMaterial FromPin(string roomPin)
        {
            byte[] pinBytes = Encoding.UTF8.GetBytes(roomPin ?? string.Empty);
            using (Rfc2898DeriveBytes kdf = new Rfc2898DeriveBytes(pinBytes, AppSalt, 10000))
            {
                byte[] enc = kdf.GetBytes(32);
                byte[] mac = kdf.GetBytes(32);
                return new KeyMaterial(enc, mac);
            }
        }

        public byte[] ComputeMac(byte[] data)
        {
            return CryptoHelper.HmacSha256(MacKey, data);
        }

        public byte[] ComputeMac(byte[] a, byte[] b)
        {
            return CryptoHelper.HmacSha256(MacKey, CryptoHelper.Concat(a, b));
        }

        public byte[] DeriveSessionEncKey(byte[] clientNonce, byte[] serverNonce)
        {
            byte[] label = Encoding.UTF8.GetBytes("session-enc|");
            return CryptoHelper.HmacSha256(EncKey, CryptoHelper.Concat(label, clientNonce, serverNonce));
        }

        public byte[] DeriveSessionMacKey(byte[] clientNonce, byte[] serverNonce)
        {
            byte[] label = Encoding.UTF8.GetBytes("session-mac|");
            return CryptoHelper.HmacSha256(MacKey, CryptoHelper.Concat(label, clientNonce, serverNonce));
        }
    }

    public static class CryptoHelper
    {
        public static byte[] RandomBytes(int length)
        {
            byte[] buffer = new byte[length];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(buffer);
            }
            return buffer;
        }

        public static byte[] Sha256(byte[] data)
        {
            using (SHA256 sha = SHA256.Create())
            {
                return sha.ComputeHash(data);
            }
        }

        public static string Sha256Hex(byte[] data)
        {
            return ToHex(Sha256(data));
        }

        public static string Sha256Hex(string text)
        {
            return Sha256Hex(Encoding.UTF8.GetBytes(text ?? string.Empty));
        }

        public static string ToHex(byte[] bytes)
        {
            char[] c = new char[bytes.Length * 2];
            const string hex = "0123456789abcdef";
            for (int i = 0; i < bytes.Length; i++)
            {
                int v = bytes[i];
                c[i * 2] = hex[v >> 4];
                c[i * 2 + 1] = hex[v & 0x0F];
            }
            return new string(c);
        }

        public static byte[] HmacSha256(byte[] key, byte[] data)
        {
            using (HMACSHA256 hmac = new HMACSHA256(key))
            {
                return hmac.ComputeHash(data);
            }
        }

        public static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length)
                return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++)
            {
                diff |= a[i] ^ b[i];
            }
            return diff == 0;
        }

        public static byte[] EncryptAesCbc(byte[] key, byte[] iv, byte[] plaintext)
        {
            using (Aes aes = Aes.Create())
            {
                aes.KeySize = 256;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = key;
                aes.IV = iv;
                using (MemoryStream ms = new MemoryStream())
                using (CryptoStream cs = new CryptoStream(ms, aes.CreateEncryptor(), CryptoStreamMode.Write))
                {
                    cs.Write(plaintext, 0, plaintext.Length);
                    cs.FlushFinalBlock();
                    return ms.ToArray();
                }
            }
        }

        public static byte[] DecryptAesCbc(byte[] key, byte[] iv, byte[] ciphertext)
        {
            using (Aes aes = Aes.Create())
            {
                aes.KeySize = 256;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = key;
                aes.IV = iv;
                using (MemoryStream ms = new MemoryStream())
                using (CryptoStream cs = new CryptoStream(ms, aes.CreateDecryptor(), CryptoStreamMode.Write))
                {
                    cs.Write(ciphertext, 0, ciphertext.Length);
                    cs.FlushFinalBlock();
                    return ms.ToArray();
                }
            }
        }

        public static byte[] Concat(params byte[][] arrays)
        {
            int total = 0;
            for (int i = 0; i < arrays.Length; i++)
            {
                if (arrays[i] != null) total += arrays[i].Length;
            }
            byte[] result = new byte[total];
            int offset = 0;
            for (int i = 0; i < arrays.Length; i++)
            {
                if (arrays[i] == null || arrays[i].Length == 0) continue;
                Buffer.BlockCopy(arrays[i], 0, result, offset, arrays[i].Length);
                offset += arrays[i].Length;
            }
            return result;
        }
    }
}
