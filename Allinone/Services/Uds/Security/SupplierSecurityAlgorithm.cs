using System;
using Allinone.Models.Uds;
using Allinone.Services.Uds;
using Allinone.Services.Uds.Common;

namespace Allinone.Services.Uds.Security
{
    /// <summary>
    /// 
    /// </summary>
    public class SupplierSecurityAlgorithm : ISecurityAlgorithm
    {
        public string Name => "Supplier";
        public OemType Oem => OemType.Supplier;

        public byte[] CalculateKey(byte[] seed, SecurityAccessLevelType accessLevel)
        {
            if (seed == null || seed.Length == 0)
            {
                throw new ArgumentException("种子不能为空", nameof(seed));
            }

            uint seedValue = BytesToUInt(seed);
            uint keyValue = Supplier_Algorithm(seedValue);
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


        private uint Supplier_Algorithm(uint data)
        {
            // 常量定义
            const ushort TOPBIT = 0x8000;           // 最高位掩码 (1000 0000 0000 0000)
            const ushort POLYNOM_1 = 0x1021;        // 标准CRC-CCITT多项式
            const ushort POLYNOM_2 = 0x8025;        // 非标准多项式
            const ushort BITMASK = 0x0080;          // 第7位掩码 (0000 0000 1000 0000)
            const ushort INITIAL_REMINDER = 0xFFFE; // 初始余数（非标准）
            const int MSG_LEN = 2;                  // 种子字节长度

            byte[] bSeed = new byte[MSG_LEN];
            bSeed[0] = (byte)((byte)data >> 8);  // 高位字节（实际恒为0）
            bSeed[1] = (byte)data;               // 低位字节（有效部分）

            ushort remainder = INITIAL_REMINDER;
            // 处理每个字节
            for (int n = 0; n < MSG_LEN; n++)
            {
                // 将当前字节移入余数高位
                remainder ^= (ushort)(bSeed[n] << 8);
                // 处理字节中的每个位（8位）
                for (int i = 0; i < 8; i++)
                {
                    // 检查最高位是否为1
                    if ((remainder & TOPBIT) != 0)
                    {
                        // 根据第7位值选择不同多项式
                        if ((remainder & BITMASK) != 0)
                        {
                            remainder = (ushort)((remainder << 1) ^ POLYNOM_1);
                        }
                        else
                        {
                            remainder = (ushort)((remainder << 1) ^ POLYNOM_2);
                        }
                    }
                    else
                    {
                        remainder = (ushort)(remainder << 1);
                    }
                }
            }
            return remainder; // 自动转换为uint
        }
    }
}
