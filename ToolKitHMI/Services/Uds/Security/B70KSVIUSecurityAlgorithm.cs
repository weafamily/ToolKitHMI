using System;
using System.Security.Cryptography;
using ToolKitHMI.Models.Uds;
using ToolKitHMI.Services.Uds;

namespace ToolKitHMI.Services.Uds.Security
{
    public class B70KSVIUSecurityAlgorithm : ISecurityAlgorithm
    {
        public string Name => "B70KSVIU";
        public OemType Oem => OemType.B70KSVIU;

        private static readonly byte[] K_LV1 =
        {
            0xC1, 0xCC, 0x86, 0x31, 0x45, 0x34, 0xC6, 0x56,
            0xED, 0x22, 0x4A, 0xEE, 0xC3, 0xF1, 0x92, 0xFA
        };

        private static readonly byte[] Df =
        {
            0x07, 0x05, 0x0A, 0x0E, 0x0A, 0x10, 0x03, 0x10,
            0x00, 0x01, 0x0A, 0x0A, 0x08, 0x0E, 0x10, 0x0F
        };

        public byte[] CalculateKey(byte[] seed, SecurityAccessLevelType accessLevel)
        {
            if (seed == null || seed.Length == 0)
                throw new ArgumentException("种子不能为空", nameof(seed));

            byte[] sessionKey = AesCmacPrf128(K_LV1, Df);

            byte[] seedInput = seed.Length == 16 ? seed : seed.AsSpan(0, Math.Min(16, seed.Length)).ToArray();
            byte[] key = AesCmacPrf128(sessionKey, seedInput);

            byte[] result = new byte[32];
            Buffer.BlockCopy(Df, 0, result, 0, 16);
            Buffer.BlockCopy(key, 0, result, 16, 16);
            return result;
        }

        private static byte[] AesCmacPrf128(byte[] key, byte[] input)
        {
            return AesCmac128(key, input);
        }

        private static byte[] AesCmac128(byte[] key, byte[] input)
        {
            const int Bs = 16;

            using var aes = Aes.Create();
            aes.Key = key;
            aes.Padding = PaddingMode.None;

            byte[] L = aes.EncryptEcb(new byte[Bs], PaddingMode.None);

            byte[] K1 = ShiftLeftInPlace(L);
            if ((L[0] & 0x80) != 0) K1[Bs - 1] ^= 0x87;

            byte[] K2 = ShiftLeftInPlace(K1);
            if ((K1[0] & 0x80) != 0) K2[Bs - 1] ^= 0x87;

            byte[] M;
            int lastBlockOffset;

            if (input.Length == 0)
            {
                M = new byte[Bs];
                M[0] = 0x80;
                for (int i = 0; i < Bs; i++) M[i] ^= K2[i];
                lastBlockOffset = 0;
            }
            else if (input.Length % Bs == 0)
            {
                M = (byte[])input.Clone();
                lastBlockOffset = input.Length - Bs;
                for (int i = 0; i < Bs; i++) M[lastBlockOffset + i] ^= K1[i];
            }
            else
            {
                int completeLen = input.Length - (input.Length % Bs);
                M = new byte[completeLen + Bs];
                Array.Copy(input, 0, M, 0, input.Length);
                M[input.Length] = 0x80;
                lastBlockOffset = completeLen;
                for (int i = 0; i < Bs; i++) M[lastBlockOffset + i] ^= K2[i];
            }

            aes.Mode = CipherMode.CBC;
            aes.IV = new byte[Bs];
            using var encryptor = aes.CreateEncryptor();
            byte[] cbcOutput = encryptor.TransformFinalBlock(M, 0, M.Length);

            byte[] result = new byte[Bs];
            Array.Copy(cbcOutput, cbcOutput.Length - Bs, result, 0, Bs);
            return result;
        }

        private static byte[] ShiftLeftInPlace(byte[] data)
        {
            byte[] result = new byte[data.Length];
            for (int i = 0; i < data.Length; i++)
            {
                result[i] = (byte)(data[i] << 1);
                if (i < data.Length - 1 && (data[i + 1] & 0x80) != 0)
                    result[i] |= 0x01;
            }
            return result;
        }

        private static bool BytesEqual(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++)
                diff |= a[i] ^ b[i];
            return diff == 0;
        }
    }
}