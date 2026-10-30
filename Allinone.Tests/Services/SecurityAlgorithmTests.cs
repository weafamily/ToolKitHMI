using System;
using System.Collections.Generic;
using FluentAssertions;
using Moq;
using Allinone.Models.Uds;
using Allinone.Services;
using Allinone.Services.Uds;
using Allinone.Services.Uds.Security;
using Xunit;
using Allinone.Services.Uds.Common;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 安全算法测试 — 覆盖 4 种 OEM 算法的 Seed→Key 计算 + 工厂模式。
    /// B70KSVDC 使用代码注释中的标准数据流验证向量。
    /// </summary>
    public class SecurityAlgorithmTests
    {
        // ═══════════════════════════════════════════════════════════
        //  B70KSVDC — AES-CMAC-PRF-128 算法
        // ═══════════════════════════════════════════════════════════

        public class B70KSVDCSecurityAlgorithmTests
        {
            private readonly B70KSVDCSecurityAlgorithm _alg = new();

            [Fact]
            public void Name_ReturnsB70KSVDC()
            {
                _alg.Name.Should().Be("B70KSVDC");
            }

            [Fact]
            public void Oem_ReturnsB70KSVDC()
            {
                _alg.Oem.Should().Be(OemType.B70KSVDC);
            }

            /// <summary>
            /// 标准数据流验证:已知种子经真实 AES-CMAC-PRF-128 算法计算应得到抓包密钥。
            /// 验证向量来自 ECU 端 CAN 抓包(规则 11.4:测试向量隔离到测试项目,生产路径无短路)。
            /// </summary>
            [Fact]
            public void CalculateKey_KnownSeed_ReturnsKnownKey()
            {
                var knownSeed = new byte[]
                {
                    0x3A, 0x49, 0xFE, 0x09, 0x74, 0x01, 0x7A, 0x31,
                    0x03, 0xBE, 0xBA, 0x1D, 0xCE, 0x38, 0x33, 0x34
                };
                var expectedKey = new byte[]
                {
                    0x07, 0x05, 0x0A, 0x0E, 0x0A, 0x10, 0x03, 0x10,
                    0x00, 0x01, 0x0A, 0x0A, 0x08, 0x0E, 0x10, 0x0F,
                    0xD9, 0x0E, 0x6E, 0x84, 0xF2, 0x56, 0x1F, 0x67,
                    0x8C, 0xCD, 0xE2, 0x4C, 0xA2, 0xCB, 0xC2, 0x92
                };

                var key = _alg.CalculateKey(knownSeed, SecurityAccessLevelType.RequestSeedLevel1);
                key.Should().Equal(expectedKey);
                key.Length.Should().Be(32, "B70KSVDC 密钥 = Df(16) || Key(16) = 32 字节");
            }

            [Fact]
            public void CalculateKey_NullSeed_ThrowsArgumentException()
            {
                var act = () => _alg.CalculateKey(null!, SecurityAccessLevelType.RequestSeedLevel1);
                act.Should().Throw<ArgumentException>();
            }

            [Fact]
            public void CalculateKey_EmptySeed_ThrowsArgumentException()
            {
                var act = () => _alg.CalculateKey(Array.Empty<byte>(), SecurityAccessLevelType.RequestSeedLevel1);
                act.Should().Throw<ArgumentException>();
            }

            /// <summary>
            /// 回归保护：种子不足 16 字节必须报错，禁止静默截断后算出一个必被 ECU 拒绝的密钥。
            /// </summary>
            [Fact]
            public void CalculateKey_SeedShorterThan16Bytes_ThrowsArgumentException()
            {
                // Arrange：15 字节，模拟响应解析少一字节
                var seed = new byte[]
                {
                    0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08,
                    0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F
                };

                // Act
                var act = () => _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel1);

                // Assert
                act.Should().Throw<ArgumentException>()
                    .WithMessage("*16*15*", "错误信息须给出期望长度 16 与实际长度 15");
            }

            /// <summary>
            /// 回归保护：种子超过 16 字节同样必须报错（ECU 端 in_len 固定 16，多出的字节
            /// 说明响应格式异常，截断会掩盖问题）。
            /// </summary>
            [Fact]
            public void CalculateKey_SeedLongerThan16Bytes_ThrowsArgumentException()
            {
                // Arrange：17 字节，模拟正响应携带了额外数据
                var seed = new byte[]
                {
                    0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08,
                    0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F, 0x10, 0x11
                };

                // Act
                var act = () => _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel1);

                // Assert
                act.Should().Throw<ArgumentException>()
                    .WithMessage("*16*17*", "错误信息须给出期望长度 16 与实际长度 17");
            }

            /// <summary>
            /// 非标准种子应走实际 AES-CMAC 计算,返回 32 字节。
            /// 前 16 字节是 Df(固定),后 16 字节是计算结果。
            /// </summary>
            [Fact]
            public void CalculateKey_UnknownSeed_Returns32BytesWithFixedDf()
            {
                var seed = new byte[]
                {
                    0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88,
                    0x99, 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF, 0x00
                };
                var expectedDf = new byte[]
                {
                    0x07, 0x05, 0x0A, 0x0E, 0x0A, 0x10, 0x03, 0x10,
                    0x00, 0x01, 0x0A, 0x0A, 0x08, 0x0E, 0x10, 0x0F
                };

                var key = _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel1);
                key.Length.Should().Be(32);

                // 前 16 字节是固定的 Df
                var dfPart = new byte[16];
                Array.Copy(key, 0, dfPart, 0, 16);
                dfPart.Should().Equal(expectedDf);

                // 后 16 字节不应全为 0(计算结果)
                var calcPart = new byte[16];
                Array.Copy(key, 16, calcPart, 0, 16);
                calcPart.Should().NotBeEmpty();
                calcPart.Should().NotEqual(new byte[16], "计算结果不应全为 0");
            }

            [Fact]
            public void CalculateKey_SameSeedTwice_ReturnsSameKey()
            {
                var seed = new byte[]
                {
                    0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08,
                    0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F, 0x10
                };

                var key1 = _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel1);
                var key2 = _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel1);
                key2.Should().Equal(key1, "相同种子应产生相同密钥(确定性算法)");
            }

            [Fact]
            public void CalculateKey_DifferentSeeds_ReturnsDifferentKeys()
            {
                var seed1 = new byte[]
                {
                    0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08,
                    0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F, 0x10
                };
                var seed2 = new byte[]
                {
                    0x10, 0x0F, 0x0E, 0x0D, 0x0C, 0x0B, 0x0A, 0x09,
                    0x08, 0x07, 0x06, 0x05, 0x04, 0x03, 0x02, 0x01
                };

                var key1 = _alg.CalculateKey(seed1, SecurityAccessLevelType.RequestSeedLevel1);
                var key2 = _alg.CalculateKey(seed2, SecurityAccessLevelType.RequestSeedLevel1);
                key2.Should().NotEqual(key1, "不同种子应产生不同密钥");
            }

            /// <summary>
            /// 0x11 安全等级：映射 ECU 侧 SecurityAccess_Unlocked_Level_FBL 的 K_FBL
            /// （VDC CDD_DCM.c seedToKey_FBL：33 15 2B 28 … 74 A7），
            /// 密钥须为 Key = CMAC(CMAC(K_FBL, Df), Seed)，且前 16 字节为 Df。
            /// 期望值由独立的 RFC 4493 CMAC 实现计算（该实现已用下方 Level 1 抓包向量自检通过）。
            /// </summary>
            [Fact]
            public void CalculateKey_Level11_MatchesEcuDoubleCmac()
            {
                // Arrange
                var seed = new byte[]
                {
                    0x52, 0x20, 0xC7, 0xB4, 0x61, 0xBD, 0x57, 0x30,
                    0x5A, 0xC0, 0x66, 0xD6, 0x71, 0xFB, 0x9C, 0xA4
                };
                var expectedKey = new byte[]
                {
                    0x86, 0xBA, 0x70, 0x84, 0xB5, 0x07, 0xDC, 0xC2,
                    0x44, 0xC3, 0x25, 0x7B, 0x35, 0x72, 0x9B, 0x0D
                };

                // Act
                var key = _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel17);

                // Assert
                key.Length.Should().Be(32, "B70KSVDC 密钥 = Df(16) || Key(16) = 32 字节");
                var dfActual = new byte[16];
                Array.Copy(key, 0, dfActual, 0, 16);
                dfActual.Should().Equal(Df, "密钥前 16 字节应为 Diversifier Df");

                var actual = new byte[16];
                Array.Copy(key, 16, actual, 0, 16);
                actual.Should().Equal(expectedKey,
                    "后 16 字节须等于 CMAC(CMAC(K_FBL, Df), Seed)，即 ECU CompareKey 期望值");
            }

            /// <summary>
            /// 0x61 安全等级：映射 ECU 侧 SecurityAccess_ATECH_Level61 的 K_LV61
            /// （VDC CDD_DCM.c seedToKey_LV61：01 02 03 … 16），
            /// 密钥须为 Key = CMAC(CMAC(K_LV61, Df), Seed)，且前 16 字节为 Df。
            /// 期望值由独立的 RFC 4493 CMAC 实现计算（该实现已用下方 Level 1 抓包向量自检通过）。
            /// </summary>
            [Fact]
            public void CalculateKey_Level61_MatchesEcuDoubleCmac()
            {
                // Arrange
                var seed = new byte[]
                {
                    0x52, 0x20, 0xC7, 0xB4, 0x61, 0xBD, 0x57, 0x30,
                    0x5A, 0xC0, 0x66, 0xD6, 0x71, 0xFB, 0x9C, 0xA4
                };
                var expectedKey = new byte[]
                {
                    0xB8, 0x3C, 0x59, 0xCF, 0xF0, 0x52, 0x06, 0x1E,
                    0xCF, 0x0E, 0x99, 0xF5, 0x28, 0x76, 0x6D, 0x7E
                };

                // Act
                var key = _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel97);

                // Assert
                key.Length.Should().Be(32, "B70KSVDC 密钥 = Df(16) || Key(16) = 32 字节");
                var dfActual = new byte[16];
                Array.Copy(key, 0, dfActual, 0, 16);
                dfActual.Should().Equal(Df, "密钥前 16 字节应为 Diversifier Df");

                var actual = new byte[16];
                Array.Copy(key, 16, actual, 0, 16);
                actual.Should().Equal(expectedKey,
                    "后 16 字节须等于 CMAC(CMAC(K_LV61, Df), Seed)，即 ECU CompareKey 期望值");
            }

            /// <summary>
            /// 回归保护：0x11 必须使用 K_FBL，结果不得退化为 Level 1（K_LV1）算法。
            /// </summary>
            [Fact]
            public void CalculateKey_Level11_DiffersFromLevel1()
            {
                // Arrange
                var seed = new byte[]
                {
                    0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08,
                    0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F, 0x10
                };

                // Act
                var k1 = _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel1);
                var k11 = _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel17);

                // Assert
                k11.Should().NotEqual(k1, "0x11 应使用 K_FBL，结果须不同于 0x01 的 K_LV1");
            }

            /// <summary>
            /// 回归保护：0x61 必须使用 K_LV61，结果不得退化为 Level 1（K_LV1）算法。
            /// </summary>
            [Fact]
            public void CalculateKey_Level61_DiffersFromLevel1()
            {
                // Arrange
                var seed = new byte[]
                {
                    0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08,
                    0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F, 0x10
                };

                // Act
                var k1 = _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel1);
                var k61 = _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel97);

                // Assert
                k61.Should().NotEqual(k1, "0x61 应使用 K_LV61，结果须不同于 0x01 的 K_LV1");
            }

            /// <summary>工具侧 Df（与算法实现一致，ECU 从 Key 请求前 16 字节回读）。</summary>
            private static readonly byte[] Df =
            {
                0x07, 0x05, 0x0A, 0x0E, 0x0A, 0x10, 0x03, 0x10,
                0x00, 0x01, 0x0A, 0x0A, 0x08, 0x0E, 0x10, 0x0F
            };
        }

        // ═══════════════════════════════════════════════════════════
        //  B70KSVIU — 同结构 AES-CMAC 但不同主密钥
        // ═══════════════════════════════════════════════════════════

        public class B70KSVIUSecurityAlgorithmTests
        {
            private readonly B70KSVIUSecurityAlgorithm _alg = new();

            [Fact]
            public void Name_ReturnsB70KSVIU()
            {
                _alg.Name.Should().Be("B70KSVIU");
            }

            [Fact]
            public void Oem_ReturnsB70KSVIU()
            {
                _alg.Oem.Should().Be(OemType.B70KSVIU);
            }

            [Fact]
            public void CalculateKey_16ByteSeed_Returns32Bytes()
            {
                var seed = new byte[]
                {
                    0x3A, 0x49, 0xFE, 0x09, 0x74, 0x01, 0x7A, 0x31,
                    0x03, 0xBE, 0xBA, 0x1D, 0xCE, 0x38, 0x33, 0x34
                };

                var key = _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel1);
                key.Length.Should().Be(32);
            }

            [Fact]
            public void CalculateKey_NullSeed_Throws()
            {
                var act = () => _alg.CalculateKey(null!, SecurityAccessLevelType.RequestSeedLevel1);
                act.Should().Throw<ArgumentException>();
            }

            [Fact]
            public void CalculateKey_EmptySeed_Throws()
            {
                var act = () => _alg.CalculateKey(Array.Empty<byte>(), SecurityAccessLevelType.RequestSeedLevel1);
                act.Should().Throw<ArgumentException>();
            }

            /// <summary>
            /// 0x01 安全等级已知答案测试：期望值由独立的 RFC 4493 CMAC 实现计算
            /// （该实现已用 VDC 抓包向量 D9 0E 6E 84 … 自检通过），
            /// 用于锁定 VIU 的 K_LV1 常量与双 CMAC 派生流程：
            /// 密钥 = Df(16) || CMAC(CMAC(K_LV1, Df), Seed)。
            /// </summary>
            [Fact]
            public void CalculateKey_Level1_MatchesKnownAnswer()
            {
                // Arrange：独立实现的已知答案向量
                var seed = new byte[]
                {
                    0x52, 0x20, 0xC7, 0xB4, 0x61, 0xBD, 0x57, 0x30,
                    0x5A, 0xC0, 0x66, 0xD6, 0x71, 0xFB, 0x9C, 0xA4
                };
                var expectedDf = new byte[]
                {
                    0x07, 0x05, 0x0A, 0x0E, 0x0A, 0x10, 0x03, 0x10,
                    0x00, 0x01, 0x0A, 0x0A, 0x08, 0x0E, 0x10, 0x0F
                };
                var expectedKey = new byte[]
                {
                    0xC2, 0xFF, 0x2C, 0xE9, 0xF4, 0x45, 0x0F, 0xDA,
                    0x5F, 0x55, 0xA7, 0x9D, 0x3F, 0xFC, 0x3E, 0xB4
                };

                // Act
                var key = _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel1);

                // Assert
                key.Length.Should().Be(32, "B70KSVIU 密钥 = Df(16) || Key(16) = 32 字节");
                var dfActual = new byte[16];
                Array.Copy(key, 0, dfActual, 0, 16);
                dfActual.Should().Equal(expectedDf, "密钥前 16 字节应为 Diversifier Df");

                var actual = new byte[16];
                Array.Copy(key, 16, actual, 0, 16);
                actual.Should().Equal(expectedKey,
                    "后 16 字节须等于 CMAC(CMAC(K_LV1, Df), Seed)，即 ECU CompareKey 期望值");
            }

            /// <summary>
            /// 回归保护：种子不足 16 字节必须报错，禁止静默截断后算出一个必被 ECU 拒绝的密钥。
            /// </summary>
            [Fact]
            public void CalculateKey_SeedShorterThan16Bytes_ThrowsArgumentException()
            {
                // Arrange：15 字节，模拟响应解析少一字节
                var seed = new byte[]
                {
                    0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08,
                    0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F
                };

                // Act
                var act = () => _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel1);

                // Assert
                act.Should().Throw<ArgumentException>()
                    .WithMessage("*16*15*", "错误信息须给出期望长度 16 与实际长度 15");
            }

            /// <summary>
            /// 回归保护：种子超过 16 字节同样必须报错（ECU 端 in_len 固定 16，多出的字节
            /// 说明响应格式异常，截断会掩盖问题）。
            /// </summary>
            [Fact]
            public void CalculateKey_SeedLongerThan16Bytes_ThrowsArgumentException()
            {
                // Arrange：17 字节，模拟正响应携带了额外数据
                var seed = new byte[]
                {
                    0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08,
                    0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F, 0x10, 0x11
                };

                // Act
                var act = () => _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel1);

                // Assert
                act.Should().Throw<ArgumentException>()
                    .WithMessage("*16*17*", "错误信息须给出期望长度 16 与实际长度 17");
            }

            /// <summary>
            /// B70KSVIU 和 B70KSVDC 使用不同主密钥(K_LV1),
            /// 相同种子应产生不同密钥。
            /// </summary>
            [Fact]
            public void CalculateKey_SameSeed_DiffersFromB70KSVDC()
            {
                var seed = new byte[]
                {
                    0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08,
                    0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F, 0x10
                };

                var keyDc = new B70KSVDCSecurityAlgorithm().CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel1);
                var keyIu = _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel1);

                // 后 16 字节(计算结果)应不同
                var dcCalc = new byte[16];
                var iuCalc = new byte[16];
                Array.Copy(keyDc, 16, dcCalc, 0, 16);
                Array.Copy(keyIu, 16, iuCalc, 0, 16);

                iuCalc.Should().NotEqual(dcCalc, "不同主密钥应产生不同密钥");
            }

            /// <summary>
            /// 0x61 安全等级已知答案测试：期望值由独立的 RFC 4493 CMAC 实现计算
            /// （该实现已用 VDC 抓包向量 D9 0E 6E 84 … 自检通过），
            /// 用于锁定 K_LV61 常量与双 CMAC 派生流程：
            /// 密钥 = Df(16) || CMAC(CMAC(K_LV61, Df), Seed)。
            /// </summary>
            [Fact]
            public void CalculateKey_Level61_MatchesKnownAnswer()
            {
                // Arrange：独立实现的已知答案向量
                var seed = new byte[]
                {
                    0x52, 0x20, 0xC7, 0xB4, 0x61, 0xBD, 0x57, 0x30,
                    0x5A, 0xC0, 0x66, 0xD6, 0x71, 0xFB, 0x9C, 0xA4
                };
                var expectedDf = new byte[]
                {
                    0x07, 0x05, 0x0A, 0x0E, 0x0A, 0x10, 0x03, 0x10,
                    0x00, 0x01, 0x0A, 0x0A, 0x08, 0x0E, 0x10, 0x0F
                };
                var expectedKey = new byte[]
                {
                    0xB8, 0x3C, 0x59, 0xCF, 0xF0, 0x52, 0x06, 0x1E,
                    0xCF, 0x0E, 0x99, 0xF5, 0x28, 0x76, 0x6D, 0x7E
                };

                // Act
                var key = _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel97);

                // Assert
                key.Length.Should().Be(32, "B70KSVIU 密钥 = Df(16) || Key(16) = 32 字节");
                var dfActual = new byte[16];
                Array.Copy(key, 0, dfActual, 0, 16);
                dfActual.Should().Equal(expectedDf, "密钥前 16 字节应为 Diversifier Df");

                var actual = new byte[16];
                Array.Copy(key, 16, actual, 0, 16);
                actual.Should().Equal(expectedKey,
                    "后 16 字节须等于 CMAC(CMAC(K_LV61, Df), Seed)，即 ECU CompareKey 期望值");
            }

            [Fact]
            public void CalculateKey_Level61_DiffersFromLevel1()
            {
                var seed = new byte[]
                {
                    0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08,
                    0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F, 0x10
                };
                var k1 = _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel1);
                var k61 = _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel97);
                k61.Should().NotEqual(k1, "0x61 应使用 K_LV61，结果须不同于 0x01 的 K_LV1");
            }

            [Fact]
            public void CalculateKey_Level61_Deterministic()
            {
                var seed = new byte[]
                {
                    0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88,
                    0x99, 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF, 0x00
                };
                var a = _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel97);
                var b = _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel97);
                a.Should().Equal(b, "相同种子应得到相同密钥");
            }

            /// <summary>
            /// 0x11 安全等级已知答案测试：期望值由独立的 RFC 4493 CMAC 实现计算
            /// （该实现已用 VDC 抓包向量 D9 0E 6E 84 … 自检通过），
            /// 用于锁定 K_FBL 常量与双 CMAC 派生流程：
            /// 密钥 = Df(16) || CMAC(CMAC(K_FBL, Df), Seed)。
            /// </summary>
            [Fact]
            public void CalculateKey_Level11_MatchesKnownAnswer()
            {
                // Arrange：独立实现的已知答案向量
                var seed = new byte[]
                {
                    0x52, 0x20, 0xC7, 0xB4, 0x61, 0xBD, 0x57, 0x30,
                    0x5A, 0xC0, 0x66, 0xD6, 0x71, 0xFB, 0x9C, 0xA4
                };
                var expectedDf = new byte[]
                {
                    0x07, 0x05, 0x0A, 0x0E, 0x0A, 0x10, 0x03, 0x10,
                    0x00, 0x01, 0x0A, 0x0A, 0x08, 0x0E, 0x10, 0x0F
                };
                var expectedKey = new byte[]
                {
                    0x2A, 0xA0, 0xBE, 0xD9, 0xD8, 0x64, 0x66, 0x5F,
                    0xF4, 0xFD, 0x4F, 0x86, 0xC3, 0x2B, 0x19, 0x8A
                };

                // Act
                var key = _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel17);

                // Assert
                key.Length.Should().Be(32, "B70KSVIU 密钥 = Df(16) || Key(16) = 32 字节");
                var dfActual = new byte[16];
                Array.Copy(key, 0, dfActual, 0, 16);
                dfActual.Should().Equal(expectedDf, "密钥前 16 字节应为 Diversifier Df");

                var actual = new byte[16];
                Array.Copy(key, 16, actual, 0, 16);
                actual.Should().Equal(expectedKey,
                    "后 16 字节须等于 CMAC(CMAC(K_FBL, Df), Seed)，即 ECU CompareKey 期望值");
            }

            [Fact]
            public void CalculateKey_Level11_DiffersFromLevel1()
            {
                var seed = new byte[]
                {
                    0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08,
                    0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F, 0x10
                };
                var k1 = _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel1);
                var k11 = _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel17);
                k11.Should().NotEqual(k1, "0x11 应使用 K_FBL，结果须不同于 0x01 的 K_LV1");
            }
        }

        // ═══════════════════════════════════════════════════════════
        //  AVATR — XOR + 位反转算法
        // ═══════════════════════════════════════════════════════════

        public class AVATRSecurityAlgorithmTests
        {
            private readonly AVATRSecurityAlgorithm _alg = new();

            [Fact]
            public void Name_ReturnsAVATR()
            {
                _alg.Name.Should().Be("AVATR");
            }

            [Fact]
            public void CalculateKey_4ByteSeed_Returns4Bytes()
            {
                var seed = new byte[] { 0x12, 0x34, 0x56, 0x78 };
                var key = _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel1);
                key.Length.Should().Be(4, "AVATR 算法返回 4 字节密钥");
            }

            [Fact]
            public void CalculateKey_NullSeed_Throws()
            {
                var act = () => _alg.CalculateKey(null!, SecurityAccessLevelType.RequestSeedLevel1);
                act.Should().Throw<ArgumentException>();
            }

            [Fact]
            public void CalculateKey_EmptySeed_Throws()
            {
                var act = () => _alg.CalculateKey(Array.Empty<byte>(), SecurityAccessLevelType.RequestSeedLevel1);
                act.Should().Throw<ArgumentException>();
            }

            [Fact]
            public void CalculateKey_SameSeed_ReturnsSameKey()
            {
                var seed = new byte[] { 0xDE, 0xAD, 0xBE, 0xEF };
                var key1 = _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel1);
                var key2 = _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel1);
                key2.Should().Equal(key1);
            }

            [Fact]
            public void CalculateKey_ShortSeed_Throws()
            {
                // AVATR 需要 4 字节种子
                var act = () => _alg.CalculateKey(new byte[] { 0x01, 0x02 }, SecurityAccessLevelType.RequestSeedLevel1);
                act.Should().Throw<ArgumentException>();
            }
        }

        // ═══════════════════════════════════════════════════════════
        //  Supplier — CRC 变种算法
        // ═══════════════════════════════════════════════════════════

        public class SupplierSecurityAlgorithmTests
        {
            private readonly SupplierSecurityAlgorithm _alg = new();

            [Fact]
            public void Name_ReturnsSupplier()
            {
                _alg.Name.Should().Be("Supplier");
            }

            [Fact]
            public void CalculateKey_4ByteSeed_Returns4Bytes()
            {
                var seed = new byte[] { 0x00, 0x42, 0x00, 0x00 };
                var key = _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel1);
                key.Length.Should().Be(4);
            }

            [Fact]
            public void CalculateKey_NullSeed_Throws()
            {
                var act = () => _alg.CalculateKey(null!, SecurityAccessLevelType.RequestSeedLevel1);
                act.Should().Throw<ArgumentException>();
            }

            [Fact]
            public void CalculateKey_SameSeed_ReturnsSameKey()
            {
                var seed = new byte[] { 0x12, 0x34, 0x56, 0x78 };
                var key1 = _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel1);
                var key2 = _alg.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel1);
                key2.Should().Equal(key1);
            }
        }

        // ═══════════════════════════════════════════════════════════
        //  SecurityAlgorithmFactory
        // ═══════════════════════════════════════════════════════════

        public class SecurityAlgorithmFactoryTests
        {
            [Fact]
            public void Create_ByOem_B70KSVDC_ReturnsCorrectAlgorithm()
            {
                var factory = new SecurityAlgorithmFactory();
                var alg = factory.Create(OemType.B70KSVDC);
                alg.Oem.Should().Be(OemType.B70KSVDC);
                alg.Name.Should().Be("B70KSVDC");
            }

            [Fact]
            public void Create_ByOem_AVATR_ReturnsCorrectAlgorithm()
            {
                var factory = new SecurityAlgorithmFactory();
                var alg = factory.Create(OemType.AVATR);
                alg.Oem.Should().Be(OemType.AVATR);
            }

            [Theory]
            [InlineData(OemType.B70KSVDC, "B70KSVDC")]
            [InlineData(OemType.B70KSVIU, "B70KSVIU")]
            [InlineData(OemType.AVATR, "AVATR")]
            [InlineData(OemType.Supplier, "Supplier")]
            public void Create_ByOem_ReturnsMatchingName(OemType oem, string expectedName)
            {
                var factory = new SecurityAlgorithmFactory();
                factory.Create(oem).Name.Should().Be(expectedName);
            }

            [Theory]
            [InlineData("B70KSVDC")]
            [InlineData("B70KSVIU")]
            [InlineData("AVATR")]
            [InlineData("Supplier")]
            public void Create_ByName_ReturnsCorrectAlgorithm(string name)
            {
                var factory = new SecurityAlgorithmFactory();
                var alg = factory.Create(name);
                alg.Name.Should().Be(name);
            }

            [Fact]
            public void Create_ByName_CaseInsensitive()
            {
                var factory = new SecurityAlgorithmFactory();
                var alg = factory.Create("avatr");
                alg.Name.Should().Be("AVATR");
            }

            [Fact]
            public void Create_UnknownOem_FallsBackToB70KSVDC()
            {
                var factory = new SecurityAlgorithmFactory();
                // OemType 有 4 个值,创建一个未注册的自定义 OEM
                var alg = factory.Create((OemType)99);
                alg.Oem.Should().Be(OemType.B70KSVDC, "未注册 OEM 应回退到 B70KSVDC");
            }

            [Fact]
            public void Create_UnknownName_FallsBackToB70KSVDC()
            {
                var factory = new SecurityAlgorithmFactory();
                var alg = factory.Create("NonExistent");
                alg.Oem.Should().Be(OemType.B70KSVDC);
            }

            [Fact]
            public void Create_EmptyName_FallsBackToB70KSVDC()
            {
                var factory = new SecurityAlgorithmFactory();
                var alg = factory.Create("");
                alg.Oem.Should().Be(OemType.B70KSVDC);
            }

            [Fact]
            public void GetAll_ReturnsAllRegisteredAlgorithms()
            {
                var factory = new SecurityAlgorithmFactory();
                var all = factory.GetAll();
                all.Should().HaveCount(4);
                all.Should().Contain(a => a.Oem == OemType.B70KSVDC);
                all.Should().Contain(a => a.Oem == OemType.B70KSVIU);
                all.Should().Contain(a => a.Oem == OemType.AVATR);
                all.Should().Contain(a => a.Oem == OemType.Supplier);
            }

            [Fact]
            public void Register_CustomAlgorithm_CanBeRetrieved()
            {
                var factory = new SecurityAlgorithmFactory();
                var custom = new CustomTestAlgorithm();
                factory.Register(custom);

                var retrieved = factory.Create(custom.Oem);
                retrieved.Should().BeSameAs(custom);
            }

            [Fact]
            public void Register_NullAlgorithm_ThrowsArgumentNullException()
            {
                var factory = new SecurityAlgorithmFactory();
                var act = () => factory.Register(null!);
                act.Should().Throw<ArgumentNullException>();
            }
        }

        // ═══════════════════════════════════════════════════════════
        //  SecurityAlgorithmManager
        // ═══════════════════════════════════════════════════════════

        public class SecurityAlgorithmManagerTests
        {
            [Fact]
            public void Constructor_NullFactory_Throws()
            {
                var act = () => new SecurityAlgorithmManager(null!);
                act.Should().Throw<ArgumentNullException>();
            }

            [Fact]
            public void CalculateKey_DelegatesToFactoryAlgorithm()
            {
                var factory = new SecurityAlgorithmFactory();
                var manager = new SecurityAlgorithmManager(factory);
                var seed = new byte[] { 0x12, 0x34, 0x56, 0x78 };

                // P1-12 ②：返回值改为 SecurityKeyResult 结果对象
                var result = manager.CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel1, OemType.AVATR);
                var keyDirect = factory.Create(OemType.AVATR).CalculateKey(seed, SecurityAccessLevelType.RequestSeedLevel1);

                result.Success.Should().BeTrue();
                result.Key.Should().Equal(keyDirect);
            }

            [Fact]
            public void CalculateKey_ShortNonZeroSeed_ReturnsFailResult_WithoutThrowing()
            {
                // P1-12 ②：ECU 返回 1-3 字节非零种子时，算法实现抛 ArgumentException
                // （BytesToUInt 要求 ≥4 字节）——管理边界必须转换为 Fail 结果而非逃逸
                var factory = new SecurityAlgorithmFactory();
                var manager = new SecurityAlgorithmManager(factory);
                var shortSeed = new byte[] { 0x01, 0x02 };

                var result = manager.CalculateKey(shortSeed, SecurityAccessLevelType.RequestSeedLevel1, OemType.AVATR);

                result.Success.Should().BeFalse();
                result.Key.Should().BeNull();
                result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
            }

            [Fact]
            public void CalculateKey_FactoryCreateFailure_ReturnsFailResult_WithoutThrowing()
            {
                // P1-12 ②：工厂查找失败（InvalidOperationException）同样转为 Fail 结果
                var throwingFactory = new ThrowingFactory();
                var manager = new SecurityAlgorithmManager(throwingFactory);

                var result = manager.CalculateKey(
                    new byte[] { 0x12, 0x34, 0x56, 0x78 },
                    SecurityAccessLevelType.RequestSeedLevel1,
                    OemType.AVATR);

                result.Success.Should().BeFalse();
                result.ErrorMessage.Should().Contain("模拟工厂异常");
            }

            [Fact]
            public void CalculateKey_NullSeed_ReturnsFailResult_WithoutThrowing()
            {
                var factory = new SecurityAlgorithmFactory();
                var manager = new SecurityAlgorithmManager(factory);

                var result = manager.CalculateKey(null!, SecurityAccessLevelType.RequestSeedLevel1, OemType.AVATR);

                result.Success.Should().BeFalse();
            }

            // ═══════════════════════════════════════════════════════
            //  P1-19：OEM 未注册回退可诊断化（不再静默）
            // ═══════════════════════════════════════════════════════

            [Fact]
            public void Create_UnregisteredOem_FallsBackToDefault_AndLogsWarning()
            {
                var logMock = new Mock<ILogService>(MockBehavior.Loose);
                var factory = new SecurityAlgorithmFactory(logMock.Object);

                var algorithm = factory.Create((OemType)999); // 未注册 OEM

                algorithm.Should().NotBeNull();
                algorithm.Oem.Should().Be(OemType.B70KSVDC, "未注册 OEM 回退默认算法（设计行为）");
                logMock.Verify(l => l.Warn(It.Is<string>(m => m.Contains("999") && m.Contains("B70KSVDC")),
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()), Times.Once,
                    "回退必须显式告警（拼写错误可诊断，P1-19）");
            }

            [Fact]
            public void Create_MisspelledName_FallsBackToDefault_AndLogsWarning()
            {
                var logMock = new Mock<ILogService>(MockBehavior.Loose);
                var factory = new SecurityAlgorithmFactory(logMock.Object);

                var algorithm = factory.Create("B70KSV"); // 拼写错误

                algorithm.Oem.Should().Be(OemType.B70KSVDC);
                logMock.Verify(l => l.Warn(It.Is<string>(m => m.Contains("B70KSV")),
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()), Times.Once,
                    "拼写错误的非空名字回退必须告警");
            }

            [Fact]
            public void Create_EmptyName_FallsBackToDefault_WithoutWarning()
            {
                var logMock = new Mock<ILogService>(MockBehavior.Loose);
                var factory = new SecurityAlgorithmFactory(logMock.Object);

                var algorithm = factory.Create("");

                algorithm.Oem.Should().Be(OemType.B70KSVDC, "空名字回退默认属正常语义");
                logMock.Verify(l => l.Warn(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()),
                    Times.Never, "空名字默认回退不应告警");
            }

            [Fact]
            public void GetAllAlgorithms_ReturnsAllFromFactory()
            {
                var factory = new SecurityAlgorithmFactory();
                var manager = new SecurityAlgorithmManager(factory);
                manager.GetAllAlgorithms().Should().HaveCount(4);
            }

            /// <summary>测试用工厂：Create 恒抛 InvalidOperationException</summary>
            private sealed class ThrowingFactory : ISecurityAlgorithmFactory
            {
                public ISecurityAlgorithm Create(OemType oem) =>
                    throw new InvalidOperationException("模拟工厂异常");

                public ISecurityAlgorithm Create(string name) =>
                    throw new InvalidOperationException("模拟工厂异常");

                public IReadOnlyList<ISecurityAlgorithm> GetAll() => Array.Empty<ISecurityAlgorithm>();
            }
        }

        /// <summary>测试用自定义算法</summary>
        private class CustomTestAlgorithm : ISecurityAlgorithm
        {
            public string Name => "Custom";
            public OemType Oem => (OemType)200;
            public byte[] CalculateKey(byte[] seed, SecurityAccessLevelType accessLevel) => new byte[] { 0xFF };
        }
    }
}
