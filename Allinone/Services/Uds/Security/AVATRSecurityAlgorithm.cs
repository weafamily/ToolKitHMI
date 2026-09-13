using System;
using Allinone.Models.Uds;
using Allinone.Services.Uds;
using Allinone.Services.Uds.Common;

namespace Allinone.Services.Uds.Security
{
    /// <summary>
    /// AVATR 安全算法（XOR + 位反转）：种子与常量异或、位反转后异或，两结果相加得 4 字节密钥。
    /// </summary>
    public class AVATRSecurityAlgorithm : ISecurityAlgorithm
    {
        public string Name => "AVATR";
        public OemType Oem => OemType.AVATR;

        public byte[] CalculateKey(byte[] seed, SecurityAccessLevelType accessLevel)
        {
            if (seed == null || seed.Length == 0)
            {
                throw new ArgumentException("种子不能为空", nameof(seed));
            }

            uint seedValue = BytesToUInt(seed);
            uint keyValue = AVATR_Algorithm(seedValue);
            return UIntToBytes(keyValue);
        }

        private uint BytesToUInt(byte[] bytes, int startIndex = 0)
        {
            if (bytes == null || bytes.Length - startIndex < 4)
            {
                throw new ArgumentException("字节数组长度不足4字节");
            }

            return (uint)(bytes[startIndex] << 24) |
                   (uint)(bytes[startIndex + 1] << 16) |
                   (uint)(bytes[startIndex + 2] << 8) |
                   bytes[startIndex + 3];
        }

        private byte[] UIntToBytes(uint value)
        {
            return new byte[]
            {
            (byte)(value >> 24),
            (byte)(value >> 16),
            (byte)(value >> 8),
            (byte)(value >> 0)
            };
        }

        private uint AVATR_Algorithm(uint data)
        {
            byte[] AppKeyConst = { 0xD0, 0xB2, 0x43, 0x49 };

            byte[] seed = new byte[4];
            seed[0] = (byte)(data >> 0);  // LSB
            seed[1] = (byte)(data >> 8);
            seed[2] = (byte)(data >> 16);
            seed[3] = (byte)(data >> 24); // MSB

            uint reversedSeed = 0;
            for (int i = 0; i < 32; i++)
            {
                uint bit = (data >> i) & 0x01;

                reversedSeed |= bit << (31 - i);
            }

            byte[] reversedSeedBytes = new byte[4];
            reversedSeedBytes[0] = (byte)(reversedSeed >> 0);
            reversedSeedBytes[1] = (byte)(reversedSeed >> 8);
            reversedSeedBytes[2] = (byte)(reversedSeed >> 16);
            reversedSeedBytes[3] = (byte)(reversedSeed >> 24);

            byte[] key1 = new byte[4];
            byte[] key2 = new byte[4];
            for (int i = 0; i < 4; i++)
            {
                key1[i] = (byte)(seed[i] ^ AppKeyConst[i]);
                key2[i] = (byte)(reversedSeedBytes[i] ^ AppKeyConst[i]);
            }

            uint keyPart1 = (uint)(key1[3] << 24) | (uint)(key1[2] << 16) | (uint)(key1[1] << 8) | key1[0];
            uint keyPart2 = (uint)(key2[3] << 24) | (uint)(key2[2] << 16) | (uint)(key2[1] << 8) | key2[0];

            return keyPart1 + keyPart2;
        }
    }
}
