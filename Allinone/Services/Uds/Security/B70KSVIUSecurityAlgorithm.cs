using System;
using System.Security.Cryptography;
using Allinone.Models.Uds;
using Allinone.Services.Uds;
using Allinone.Services.Uds.Common;

namespace Allinone.Services.Uds.Security
{
    public class B70KSVIUSecurityAlgorithm : ISecurityAlgorithm
    {
        public string Name => "B70KSVIU";
        public OemType Oem => OemType.B70KSVIU;

        /// <summary>种子长度：VIU Dcm 配置中三个等级 SeedResLength 均为 16（Dcm_Lcfg.c）。</summary>
        private const int SeedLength = 16;

        private static readonly byte[] K_LV1 =
        {
            0xC1, 0xCC, 0x86, 0x31, 0x45, 0x34, 0xC6, 0x56,
            0xED, 0x22, 0x4A, 0xEE, 0xC3, 0xF1, 0x92, 0xFA
        };

        // 0x61 安全等级主密钥（与 ECU 侧 CDD_DCM.c SecurityAccess_ATECH_Level61 的 K_LV61 一致）
        private static readonly byte[] K_LV61 =
        {
            0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08,
            0x09, 0x10, 0x11, 0x12, 0x13, 0x14, 0x15, 0x16
        };

        // 0x11 安全等级主密钥（与 ECU 侧 CDD_DCM.c SecurityAccess_Unlocked_Level_FBL 的 K_FBL 一致）
        private static readonly byte[] K_FBL =
        {
            0xF4, 0xDF, 0xFC, 0x99, 0xFA, 0xCE, 0x13, 0x6F,
            0xFA, 0x91, 0x89, 0xD8, 0xB4, 0xA5, 0x96, 0xF9
        };

        private static readonly byte[] Df =
        {
            0x07, 0x05, 0x0A, 0x0E, 0x0A, 0x10, 0x03, 0x10,
            0x00, 0x01, 0x0A, 0x0A, 0x08, 0x0E, 0x10, 0x0F
        };

        public byte[] CalculateKey(byte[] seed, SecurityAccessLevelType accessLevel)
        {
            if (seed == null)
                throw new ArgumentNullException(nameof(seed), "种子不能为空");

            // ECU 端 seedToKey_CMAC 的 in_len 硬编码为 16（仅取 Seed[0..15]），
            // 长度不符时若继续截断会算出与 ECU 不一致的密钥（NRC 0x35 invalidKey），
            // 且会掩盖响应格式异常，故此处严格校验，不做任何静默截断。
            if (seed.Length != SeedLength)
                throw new ArgumentException(
                    $"种子长度必须为 {SeedLength} 字节，实际为 {seed.Length} 字节。" +
                    "请确认 ECU 正响应为 67 <level> + 16 字节种子；" +
                    "长度不符说明响应/解析异常，继续计算只会得到 ECU 拒绝的密钥",
                    nameof(seed));

            // 主密钥按安全等级选择：
            //   0x11 → K_FBL（与 ECU 侧 CDD_DCM.c SecurityAccess_Unlocked_Level_FBL 一致）
            //   0x61 → K_LV61（与 ECU 侧 CDD_DCM.c SecurityAccess_ATECH_Level61 一致）
            //   其余(0x01/0x03/0x05…) → K_LV1
            // 算法与 ECU 侧 seedToKey_CMAC 一致：SessionKey = CMAC(K, Df)，Key = CMAC(SessionKey, Seed)。
            // Df 为工具侧自选的 16 字节 Diversifier，ECU 在 CompareKey 时直接从密钥前 16 字节回读
            // （wku8_key[0]），无需与 ECU 预共享，故各等级复用同一 Df 即可。
            byte[] masterKey = accessLevel switch
            {
                SecurityAccessLevelType.RequestSeedLevel17 => K_FBL,
                SecurityAccessLevelType.RequestSeedLevel97 => K_LV61,
                _ => K_LV1
            };

            byte[] sessionKey = AesCmacPrf128(masterKey, Df);

            // 与 ECU seedToKey_CMAC 的 in_len=16 严格对齐（长度已在上方校验，不做截断）
            byte[] key = AesCmacPrf128(sessionKey, seed);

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
    }
}