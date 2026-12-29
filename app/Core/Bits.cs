using System;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.Core;

namespace Moonlight.Core
{
    // Small byte and crypto helpers for pairing.
    internal static class Bits
    {
        public static byte[] Random(int size) { return CryptographicBuffer.GenerateRandom((uint)size).ToArray(); }
        public static string Hex(byte[] data) { return CryptographicBuffer.EncodeToHexString(data.AsBuffer()); }

        public static byte[] Unhex(string text)
        {
            if (text.Length == 0) return new byte[0];
            try { return CryptographicBuffer.DecodeFromHexString(text).ToArray(); }
            catch (Exception) { return new byte[0]; }
        }

        public static byte[] Sha256(byte[] data)
        {
            return HashAlgorithmProvider.OpenAlgorithm(HashAlgorithmNames.Sha256).HashData(data.AsBuffer()).ToArray();
        }

        private static CryptographicKey AesKey(byte[] key)
        {
            return SymmetricKeyAlgorithmProvider.OpenAlgorithm(SymmetricAlgorithmNames.AesEcb).CreateSymmetricKey(key.AsBuffer());
        }

        public static byte[] AesEncrypt(byte[] data, byte[] key)
        {
            var padded = new byte[(data.Length + 15) / 16 * 16];
            Array.Copy(data, padded, data.Length);
            return CryptographicEngine.Encrypt(AesKey(key), padded.AsBuffer(), null).ToArray();
        }

        public static byte[] AesDecrypt(byte[] data, byte[] key)
        {
            if (data.Length == 0 || data.Length % 16 != 0) return new byte[0];
            return CryptographicEngine.Decrypt(AesKey(key), data.AsBuffer(), null).ToArray();
        }

        public static byte[] Slice(byte[] data, int start, int length)
        {
            var part = new byte[length];
            Array.Copy(data, start, part, 0, length);
            return part;
        }

        public static byte[] Join(params byte[][] parts)
        {
            int size = 0, at = 0;
            foreach (var part in parts) size += part.Length;
            var all = new byte[size];
            foreach (var part in parts) { part.CopyTo(all, at); at += part.Length; }
            return all;
        }

        public static bool Same(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            int difference = 0;
            for (int i = 0; i < a.Length; i++) difference |= a[i] ^ b[i];
            return difference == 0;
        }
    }
}
