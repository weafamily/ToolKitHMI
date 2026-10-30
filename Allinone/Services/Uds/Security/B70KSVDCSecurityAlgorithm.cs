using System;
using System.Security.Cryptography;
using Allinone.Models.Uds;
using Allinone.Services.Uds;
using Allinone.Services.Uds.Common;

namespace Allinone.Services.Uds.Security
{
    /// <summary>
    /// B70KSVDC 安全算法 — 基于 AES-CMAC-PRF-128 的 Seed→Key 实现。
    ///
    /// 算法来源：ECU 端 CDD_DCM.c 的三个 seedToKey 函数（C / mbedTLS 实现），
    /// 测试端需逆向计算 Key。VDC 支持 3 个安全等级，各自使用独立的主密钥：
    ///   0x01/0x02 → seedToKey_LV1  (K_LV1)
    ///   0x11/0x12 → seedToKey_FBL  (K_FBL)
    ///   0x61/0x62 → seedToKey_LV61 (K_LV61)
    ///
    /// 计算流程（三个等级相同，仅主密钥不同）：
    ///   1. SessionKey = AES-CMAC-PRF-128(K_level, Df)   // 主密钥派生会话密钥
    ///   2. Key        = AES-CMAC-PRF-128(SessionKey, Seed)  // 会话密钥+种子派生密钥
    ///   3. 发送 Df(16) || Key(16) 共 32 字节作为 27 0x 的密钥数据
    /// </summary>
    public class B70KSVDCSecurityAlgorithm : ISecurityAlgorithm
    {
        public string Name => "B70KSVDC";
        public OemType Oem => OemType.B70KSVDC;

        // ============================================================
        // 算法常量（来自 ECU 端 seedToKey_LV1 / seedToKey_FBL / seedToKey_LV61 函数）
        // ============================================================

        /// <summary>种子长度：VDC Dcm 配置中三个等级 SeedResLength 均为 16（Dcm_Cfg.h）。</summary>
        private const int SeedLength = 16;

        /// <summary>K_LV1: 等级 0x01/0x02 主密钥（对应 ECU seedToKey_LV1，AES-128 密钥，16 字节）</summary>
        private static readonly byte[] K_LV1 =
        {
            0x44, 0xF8, 0xC2, 0xBE, 0x29, 0x8E, 0x70, 0xDE,
            0x3D, 0x90, 0x73, 0xFB, 0x14, 0x46, 0x86, 0x77
        };

        /// <summary>K_FBL: 等级 0x11/0x12 主密钥（对应 ECU seedToKey_FBL，AES-128 密钥，16 字节）</summary>
        private static readonly byte[] K_FBL =
        {
            0x33, 0x15, 0x2B, 0x28, 0x29, 0x2A, 0x50, 0xCA,
            0x1F, 0xED, 0xB1, 0x76, 0xAF, 0xE7, 0x74, 0xA7
        };

        /// <summary>K_LV61: 等级 0x61/0x62 主密钥（对应 ECU seedToKey_LV61，AES-128 密钥，16 字节）</summary>
        private static readonly byte[] K_LV61 =
        {
            0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08,
            0x09, 0x10, 0x11, 0x12, 0x13, 0x14, 0x15, 0x16
        };

        /// <summary>
        /// Df: 多样化因子（测试端提供，ECU 用于派生会话密钥）。
        /// 取自标准数据流中 27 02 请求的前 16 字节，作为固定多样化输入。
        /// </summary>
        private static readonly byte[] Df =
        {
            0x07, 0x05, 0x0A, 0x0E, 0x0A, 0x10, 0x03, 0x10,
            0x00, 0x01, 0x0A, 0x0A, 0x08, 0x0E, 0x10, 0x0F
        };

        // ============================================================
        // 标准数据流验证向量已隔离到测试项目
        // （Allinone.Tests/Services/SecurityAlgorithmTests.cs，规则 11.4）
        // ============================================================

        /// <summary>
        /// 根据种子计算密钥（实现 ISecurityAlgorithm 接口）。
        /// 主密钥按安全等级选择（0x11→K_FBL、0x61→K_LV61、其余→K_LV1），
        /// 算法本身三个等级一致（对应 ECU 端 seedToKey_LV1/FBL/LV61）。
        /// </summary>
        /// <param name="seed">ECU 返回的种子（已剥离 SID/子功能字节，必须为 16 字节）</param>
        /// <param name="accessLevel">安全访问等级（RequestSeed 等级；SendKey 等级由协议栈归一化为 Seed-1）</param>
        /// <returns>32 字节密钥 = Df(16) || Key(16)</returns>
        /// <exception cref="ArgumentNullException">seed 为 null</exception>
        /// <exception cref="ArgumentException">种子长度不是 16 字节</exception>
        public byte[] CalculateKey(byte[] seed, SecurityAccessLevelType accessLevel)
        {
            if (seed == null)
                throw new ArgumentNullException(nameof(seed), "种子不能为空");

            // ECU 端 seedToKey 的 in_len 硬编码为 16（仅取 Seed[0..15]），
            // 长度不符时若继续截断/补齐会算出与 ECU 不一致的密钥（NRC 0x35 invalidKey），
            // 且会掩盖响应格式异常，故此处严格校验，不做任何静默截断。
            if (seed.Length != SeedLength)
                throw new ArgumentException(
                    $"种子长度必须为 {SeedLength} 字节，实际为 {seed.Length} 字节。" +
                    "请确认 ECU 正响应为 67 <level> + 16 字节种子；" +
                    "长度不符说明响应/解析异常，继续计算只会得到 ECU 拒绝的密钥",
                    nameof(seed));

            // 主密钥选择：对应 ECU 端 CDD_DCM.c 的三个 seedToKey 函数
            //   0x11 → seedToKey_FBL (SecurityAccess_Unlocked_Level_FBL)
            //   0x61 → seedToKey_LV61 (SecurityAccess_ATECH_Level61)
            //   其余 → seedToKey_LV1 (SecurityAccess_Unlocked_Level_1)
            byte[] masterKey = accessLevel switch
            {
                SecurityAccessLevelType.RequestSeedLevel17 => K_FBL,
                SecurityAccessLevelType.RequestSeedLevel97 => K_LV61,
                _ => K_LV1
            };

            // ------------------------------------------------------------
            // 实际算法计算（三个等级同构，仅主密钥不同）
            // 对应 C 代码:
            //   mbedtls_aes_cmac_prf_128(K_level, 16, Df, 16, Sseion_Key);
            //   mbedtls_aes_cmac_prf_128(Sseion_Key, 16, Seed, 16, Key);
            // ------------------------------------------------------------

            // Step 1: SessionKey = AES-CMAC-PRF-128(K_level, Df)
            byte[] sessionKey = AesCmacPrf128(masterKey, Df);

            // Step 2: Key = AES-CMAC-PRF-128(SessionKey, Seed)
            // 与 ECU seedToKey 的 in_len=16 严格对齐（长度已在上方校验，不做截断）
            byte[] key = AesCmacPrf128(sessionKey, seed);

            // Step 3: 拼接 Df(16) || Key(16) = 32 字节密钥
            byte[] result = new byte[32];
            Buffer.BlockCopy(Df, 0, result, 0, 16);
            Buffer.BlockCopy(key, 0, result, 16, 16);
            return result;
        }

        // ============================================================
        // AES-CMAC-PRF-128 实现（对应 mbedtls_aes_cmac_prf_128）
        // ============================================================

        /// <summary>
        /// AES-CMAC-PRF-128（RFC 4615）。
        /// 对应 C 端 mbedtls_aes_cmac_prf_128(key, key_length, input, in_len, output)。
        ///
        /// 当 key_length == 16 (MBEDTLS_AES_BLOCK_SIZE) 时，mbedtls_aes_cmac_prf_128
        /// 直接使用 key 作为 CMAC 密钥（不走 zero_key 派生分支），等同于：
        ///   output = AES-CMAC-128(key, input)
        ///
        /// 手动实现 AES-CMAC (RFC 4493)，覆盖 mbedTLS 的 mbedtls_cipher_cmac +
        /// mbedtls_cipher_info_from_type。使用 .NET 内置 Aes (ECB/CBC) 作为底层原语。
        /// </summary>
        /// <param name="key">CMAC 密钥（16 字节）</param>
        /// <param name="input">输入数据</param>
        /// <returns>16 字节 CMAC 输出</returns>
        private static byte[] AesCmacPrf128(byte[] key, byte[] input)
        {
            return AesCmac128(key, input);
        }

        /// <summary>
        /// AES-CMAC-128 (RFC 4493) 手动实现。
        /// 算法步骤：
        ///   1. 用 AES-ECB 加密全零块得到 L，派生子密钥 K1/K2
        ///   2. 对输入分块，最后一块与 K1(完整块) 或 K2(补齐块) XOR
        ///   3. CBC-MAC（零 IV）加密修改后的消息，取最后一块作为 CMAC
        /// </summary>
        private static byte[] AesCmac128(byte[] key, byte[] input)
        {
            const int Bs = 16; // AES 块大小

            using var aes = Aes.Create();
            aes.Key = key;
            aes.Padding = PaddingMode.None;

            // ---- Step 1: 生成子密钥 K1, K2 (RFC 4493 §2.4) ----
            byte[] L = aes.EncryptEcb(new byte[Bs], PaddingMode.None);

            byte[] K1 = ShiftLeftInPlace(L);
            if ((L[0] & 0x80) != 0) K1[Bs - 1] ^= 0x87;

            byte[] K2 = ShiftLeftInPlace(K1);
            if ((K1[0] & 0x80) != 0) K2[Bs - 1] ^= 0x87;

            // ---- Step 2: 准备修改后的消息 M (最后一块与子密钥 XOR) ----
            byte[] M;
            int lastBlockOffset;

            if (input.Length == 0)
            {
                // 空消息：补齐块 0x80 00...00 XOR K2
                M = new byte[Bs];
                M[0] = 0x80;
                for (int i = 0; i < Bs; i++) M[i] ^= K2[i];
                lastBlockOffset = 0;
            }
            else if (input.Length % Bs == 0)
            {
                // 完整块：最后一块 XOR K1
                M = (byte[])input.Clone();
                lastBlockOffset = input.Length - Bs;
                for (int i = 0; i < Bs; i++) M[lastBlockOffset + i] ^= K1[i];
            }
            else
            {
                // 不完整最后一块：补 0x80 后 XOR K2
                int completeLen = input.Length - (input.Length % Bs);
                M = new byte[completeLen + Bs];
                Array.Copy(input, 0, M, 0, input.Length);
                M[input.Length] = 0x80;
                lastBlockOffset = completeLen;
                for (int i = 0; i < Bs; i++) M[lastBlockOffset + i] ^= K2[i];
            }

            // ---- Step 3: CBC-MAC（零 IV），取最后一块 ----
            aes.Mode = CipherMode.CBC;
            aes.IV = new byte[Bs];
            using var encryptor = aes.CreateEncryptor();
            byte[] cbcOutput = encryptor.TransformFinalBlock(M, 0, M.Length);

            byte[] result = new byte[Bs];
            Array.Copy(cbcOutput, cbcOutput.Length - Bs, result, 0, Bs);
            return result;
        }

        /// <summary>
        /// 将 16 字节数组按整体左移 1 位（大端），返回新数组。
        /// 用于 AES-CMAC 子密钥生成 (RFC 4493 §2.4)。
        /// </summary>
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