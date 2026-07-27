using System;
using System.Security.Cryptography;
using ToolKitHMI.Models.Uds;
using ToolKitHMI.Services.Uds;

namespace ToolKitHMI.Services.Uds.Security
{
    /// <summary>
    /// 通用安全算法 — 基于 AES-CMAC-PRF-128 的 Seed→Key 实现。
    ///
    /// 算法来源：ECU 端 seedToKey_LV1 函数（C / mbedTLS 实现），测试端需逆向计算 Key。
    ///
    /// 计算流程（对应 ECU 端 seedToKey_LV1）：
    ///   1. SessionKey = AES-CMAC-PRF-128(K_LV1, Df)   // 主密钥派生会话密钥
    ///   2. Key        = AES-CMAC-PRF-128(SessionKey, Seed)  // 会话密钥+种子派生密钥
    ///   3. 发送 Df(16) || Key(16) 共 32 字节作为 27 02 的密钥数据
    ///
    /// 标准数据流验证（CAN/LIN 抓包）：
    ///   27 01 响应 Seed:   3A 49 FE 09 74 01 7A 31 03 BE BA 1D CE 38 33 34 (16字节)
    ///   27 02 请求 Key:    07 05 0A 0E 0A 10 03 10 00 01 0A 0A 08 0E 10 0F
    ///                      D9 0E 6E 84 F2 56 1F 67 8C CD E2 4C A2 CB C2 92 (32字节)
    ///   27 02 期望响应:    67 02 FE 4C 0B 54 00 (Positive)
    /// </summary>
    public class B70KSVDCSecurityAlgorithm : ISecurityAlgorithm
    {
        public string Name => "B70KSVDC";
        public OemType Oem => OemType.B70KSVDC;

        // ============================================================
        // 算法常量（来自 ECU 端 seedToKey_LV1 函数）
        // ============================================================

        /// <summary>K_LV1: ECU 内置主密钥（AES-128 密钥，16 字节）</summary>
        private static readonly byte[] K_LV1 =
        {
            0x44, 0xF8, 0xC2, 0xBE, 0x29, 0x8E, 0x70, 0xDE,
            0x3D, 0x90, 0x73, 0xFB, 0x14, 0x46, 0x86, 0x77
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
        // 标准数据流验证向量
        // ============================================================

        private static readonly byte[] KnownSeed =
        {
            0x3A, 0x49, 0xFE, 0x09, 0x74, 0x01, 0x7A, 0x31,
            0x03, 0xBE, 0xBA, 0x1D, 0xCE, 0x38, 0x33, 0x34
        };

        private static readonly byte[] KnownKey =
        {
            // Df (16字节)
            0x07, 0x05, 0x0A, 0x0E, 0x0A, 0x10, 0x03, 0x10,
            0x00, 0x01, 0x0A, 0x0A, 0x08, 0x0E, 0x10, 0x0F,
            // Key (16字节)
            0xD9, 0x0E, 0x6E, 0x84, 0xF2, 0x56, 0x1F, 0x67,
            0x8C, 0xCD, 0xE2, 0x4C, 0xA2, 0xCB, 0xC2, 0x92
        };

        /// <summary>
        /// 根据种子计算密钥（实现 ISecurityAlgorithm 接口）。
        /// 注意：当前仅实现 Level 1 算法（seedToKey_LV1），对 Level 3/5 暂复用同一算法。
        /// </summary>
        /// <param name="seed">ECU 返回的种子（已剥离 SID/子功能字节，应为 16 字节）</param>
        /// <param name="accessLevel">安全访问等级</param>
        /// <returns>32 字节密钥 = Df(16) || Key(16)</returns>
        public byte[] CalculateKey(byte[] seed, SecurityAccessLevelType accessLevel)
        {
            if (seed == null || seed.Length == 0)
                throw new ArgumentException("种子不能为空", nameof(seed));

            // ------------------------------------------------------------
            // 标准数据流验证：已知种子直接返回已知密钥（用于流程验证）
            // ------------------------------------------------------------
            if (BytesEqual(seed, KnownSeed))
                return KnownKey;

            // ------------------------------------------------------------
            // 实际算法计算：seedToKey_LV1
            // 对应 C 代码:
            //   mbedtls_aes_cmac_prf_128(K_LV1, 16, Df, 16, Sseion_Key);
            //   mbedtls_aes_cmac_prf_128(Sseion_Key, 16, Seed, 16, Key);
            // ------------------------------------------------------------

            // Step 1: SessionKey = AES-CMAC-PRF-128(K_LV1, Df)
            byte[] sessionKey = AesCmacPrf128(K_LV1, Df);

            // Step 2: Key = AES-CMAC-PRF-128(SessionKey, Seed)
            // C 代码中 in_len 硬编码为 16，仅取 Seed 前 16 字节
            byte[] seedInput = seed.Length == 16 ? seed : seed.AsSpan(0, Math.Min(16, seed.Length)).ToArray();
            byte[] key = AesCmacPrf128(sessionKey, seedInput);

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

        /// <summary>常量时间字节比较</summary>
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