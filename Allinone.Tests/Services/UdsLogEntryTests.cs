using System;
using System.Collections.Generic;
using System.ComponentModel;
using FluentAssertions;
using Allinone.Models.Uds;
using Allinone.Services.Uds.Common;
using Allinone.Services.Uds.Core;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 共享静态 <c>DtcDescriptionCatalog</c> 的测试集合：同集合内的测试类串行执行，
    /// 避免「加载真实配置 → 刷新 DTC 查表」与「断言未定义故障码」跨类并行互相污染。
    /// </summary>
    [CollectionDefinition("DtcDescriptionCatalog")]
    public sealed class DtcDescriptionCatalogCollection
    {
        public const string Name = "DtcDescriptionCatalog";
    }

    /// <summary>
    /// UdsLogEntry 显示属性物化测试（组件 3）：
    /// CanIdDisplay 由 Direction 写入时预计算缓存，渲染期不再执行正则替换。
    /// </summary>
    [Collection(DtcDescriptionCatalogCollection.Name)]
    public class UdsLogEntryTests
    {
        [Fact]
        public void Direction_WithDlcSuffix_CanIdDisplayStripsIt()
        {
            var entry = new UdsLogEntry { Direction = "0x7E8 (dlc=8)" };

            entry.CanIdDisplay.Should().Be("0x7E8 ");
        }

        [Fact]
        public void Direction_WithoutDlcSuffix_CanIdDisplayEqualsDirection()
        {
            var entry = new UdsLogEntry { Direction = ">>>" };

            entry.CanIdDisplay.Should().Be(">>>");
        }

        [Fact]
        public void Direction_Empty_CanIdDisplayEmpty()
        {
            var entry = new UdsLogEntry { Direction = string.Empty };

            entry.CanIdDisplay.Should().BeEmpty();
        }

        [Fact]
        public void DefaultInstance_CanIdDisplayEmpty_WithoutException()
        {
            var entry = new UdsLogEntry();

            entry.CanIdDisplay.Should().BeEmpty();
        }

        [Fact]
        public void DirectionChange_RaisesCanIdDisplayPropertyChanged()
        {
            var entry = new UdsLogEntry();
            var raised = new System.Collections.Generic.List<string?>();
            entry.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

            entry.Direction = "0x7E8 (dlc=8)";

            raised.Should().Contain(nameof(UdsLogEntry.CanIdDisplay), "Direction 变更应通知 CanIdDisplay 刷新");
        }

        /// <summary>
        /// 状态列文本陈旧回归：两阶段日志合并（UdsToolViewModel.CompletePendingEntry）按
        /// "先 Status、后 IsPositive" 赋值——Status 变更触发的首次重算时 IsPositive 仍为 false
        /// （算出 "Negative"），故 IsPositive 变更必须再次通知 StatusDisplay，否则肯定响应
        /// 会永久显示为 "Negative"（仅配色触发器跟随 IsPositive 变绿，文字不刷新）。
        /// </summary>
        [Fact]
        public void StatusPositive_ThenIsPositive_RaisesStatusDisplay_ShowsPositive()
        {
            var entry = new UdsLogEntry { Status = UdsResponseStatus.Pending };
            var raised = new System.Collections.Generic.List<string?>();
            entry.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

            entry.Status = UdsResponseStatus.Positive;   // 首次重算时 IsPositive 仍为 false → "Negative"
            entry.IsPositive = true;                     // 须再次通知 StatusDisplay

            raised.Should().Contain(nameof(UdsLogEntry.StatusDisplay), "IsPositive 变更应通知 StatusDisplay 重算");
            entry.StatusDisplay.Should().Be("Positive");
        }

        // ──────────────── 卡片行显示成员（2026-10-26） ────────────────

        [Fact]
        public void TimeDisplay_ReturnsFullTimestampWithMilliseconds()
        {
            var entry = new UdsLogEntry { Timestamp = "12:34:56.789" };

            entry.TimeDisplay.Should().Be("12:34:56.789", "卡片标题行展示含毫秒的完整时间");
        }

        [Fact]
        public void TimeDisplay_EmptyTimestamp_ReturnsEmpty()
        {
            var entry = new UdsLogEntry { Timestamp = string.Empty };

            entry.TimeDisplay.Should().BeEmpty();
        }

        [Fact]
        public void Direction_WithArrow_ParsesRequestAndResponseCanIds()
        {
            var entry = new UdsLogEntry { Direction = "7E4(dlc=8)→7EC(dlc=8)" };

            entry.RequestCanId.Should().Be("7E4");
            entry.ResponseCanId.Should().Be("7EC");
        }

        [Fact]
        public void Direction_WithoutArrow_CanIdsAreEmpty()
        {
            var entry = new UdsLogEntry { Direction = ">>>" };

            entry.RequestCanId.Should().BeEmpty();
            entry.ResponseCanId.Should().BeEmpty();
        }

        [Fact]
        public void DirectionChange_RaisesCanIdPropertyChanged()
        {
            var entry = new UdsLogEntry();
            var raised = new System.Collections.Generic.List<string?>();
            entry.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

            entry.Direction = "7E4(dlc=8)→7EC(dlc=8)";

            raised.Should().Contain(nameof(UdsLogEntry.RequestCanId));
            raised.Should().Contain(nameof(UdsLogEntry.ResponseCanId));
        }

        [Fact]
        public void RequestDataLines_WrapsEvery8Bytes()
        {
            var entry = new UdsLogEntry { RequestData = "10 03 01 02 03 04 05 06 07 08 09" };

            entry.RequestDataLines.Should().Be("10 03 01 02 03 04 05 06\n07 08 09");
            entry.RequestDataLength.Should().Be(11);
        }

        [Fact]
        public void ResponseDataLines_SingleLineAndLength()
        {
            var entry = new UdsLogEntry { ResponseData = "50 03" };

            entry.ResponseDataLines.Should().Be("50 03");
            entry.ResponseDataLength.Should().Be(2);
        }

        [Fact]
        public void DataLength_IgnoresInvalidTokens()
        {
            var entry = new UdsLogEntry { RequestData = "10 03 ZZ 0x1F" };

            entry.RequestDataLength.Should().Be(2, "仅统计 2 字符且可解析为字节的片段");
        }

        [Fact]
        public void RequestDataChange_RaisesDerivedProperties()
        {
            var entry = new UdsLogEntry();
            var raised = new System.Collections.Generic.List<string?>();
            entry.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

            entry.RequestData = "10 03";

            raised.Should().Contain(nameof(UdsLogEntry.RequestDataLines));
            raised.Should().Contain(nameof(UdsLogEntry.RequestDataLength));
            raised.Should().Contain(nameof(UdsLogEntry.ServiceDescription));
        }

        [Fact]
        public void ServiceDescription_KnownServiceWithSubFunction()
        {
            var entry = new UdsLogEntry { Service = "0x10", RequestData = "10 03" };

            entry.ServiceDescription.Should().Be("[ Diagnostic Session Control ---> 扩展会话 ]");
        }

        [Fact]
        public void ServiceDescription_KnownServiceWithoutSubFunction()
        {
            var entry = new UdsLogEntry { Service = "0x85", RequestData = "85 01" };

            entry.ServiceDescription.Should().Be("[ Control DTC Setting ]",
                "0x85 未登记子功能，仅展示服务名");
        }

        [Fact]
        public void ServiceDescription_UnknownSid_FallsBackToHex()
        {
            var entry = new UdsLogEntry { Service = "0xAA" };

            entry.ServiceDescription.Should().Be("0xAA");
        }

        [Fact]
        public void ServiceDescription_InvalidServiceText_ReturnsEmpty()
        {
            var entry = new UdsLogEntry { Service = "10" };

            entry.ServiceDescription.Should().BeEmpty("长度不足/不可解析的 SID 不展示描述");
        }

        [Theory]
        [InlineData("Stack", "[ Protocol Stack ]")]
        [InlineData("CmdSequence", "[ Command Sequence ]")]
        public void ServiceDescription_ContextToken_ShowsFixedTitle(string service, string expected)
        {
            // VM 错误行的非 SID 上下文标识（协议栈级错误 / 命令序列）不得渲染为空白标题
            new UdsLogEntry { Service = service }.ServiceDescription.Should().Be(expected);
        }

        [Theory]
        [InlineData("01", "[ Security Access ---> 安全访问0x01请求种子 ]")]
        [InlineData("02", "[ Security Access ---> 安全访问0x02密钥验证 ]")]
        [InlineData("03", "[ Security Access ---> 安全访问0x03请求种子 ]")]
        [InlineData("04", "[ Security Access ---> 安全访问0x04密钥验证 ]")]
        [InlineData("61", "[ Security Access ---> 安全访问0x61请求种子 ]")]
        [InlineData("62", "[ Security Access ---> 安全访问0x62密钥验证 ]")]
        public void ServiceDescription_SecurityAccess_ShowsSubFunctionAndAction(string sub, string expected)
        {
            var entry = new UdsLogEntry { Service = "0x27", RequestData = $"27 {sub}" };

            entry.ServiceDescription.Should().Be(expected);
        }

        [Fact]
        public void ServiceDescription_ReadDid_ShowsDidAndName()
        {
            var catalog = new ParameterNameCatalog(new UdsParameterPresetConfig
            {
                Service0x22 = new List<UdsParameterPresetJson>
                {
                    new UdsParameterPresetJson
                    {
                        DataIdentifier = new UdsDataIdentifierJson
                        {
                            DataIdentifier = "0xF195",
                            DidDescription = "ECUSoftwareVersionNumber"
                        }
                    }
                }
            });

            var entry = new UdsLogEntry
            {
                Service = "0x22",
                RequestData = "22 F1 95",
                NameCatalog = catalog
            };

            entry.ServiceDescription.Should().Be(
                "[ Read Data By Identifier ---> 0xF195 - ECUSoftwareVersionNumber ]");
        }

        [Fact]
        public void ServiceDescription_ReadDid_WithoutCatalog_FallsBackToHex()
        {
            var entry = new UdsLogEntry { Service = "0x22", RequestData = "22 F1 95" };

            entry.ServiceDescription.Should().Be("[ Read Data By Identifier ---> 0xF195 ]");
        }

        [Fact]
        public void ServiceDescription_ReadDid_IgnoresPaddingBytes()
        {
            // 实测帧流带 PCI（03）与 CC 填充，填充字节不应被当作 DID
            var entry = new UdsLogEntry { Service = "0x22", RequestData = "03 22 F1 95 CC CC CC CC" };

            entry.ServiceDescription.Should().Be("[ Read Data By Identifier ---> 0xF195 ]");
        }

        [Fact]
        public void ServiceDescription_WriteDid_CanFdSingleFrameEscape_ExtractsDid()
        {
            // CAN FD 单帧逃逸：00 14 = 净荷 20 字节（2E + DID + 17 字节数据），尾部 AA 为物理填充
            var entry = new UdsLogEntry
            {
                Service = "0x2E",
                RequestData = "00 14 2E F1 90 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 AA AA AA AA"
            };

            entry.ServiceDescription.Should().Be("[ Write Data By Identifier ---> 0xF190 ]");
        }

        [Fact]
        public void ServiceDescription_WriteDid_MultiFrame_ExtractsFirstDid()
        {
            // 多帧请求：首帧 10 00 0C，净荷 2E F1 84 + 9 字节数据
            var entry = new UdsLogEntry
            {
                Service = "0x2E",
                RequestData = "10 00 0C 2E F1 84 26 11 21 00 00 00 00 00 00"
            };

            entry.ServiceDescription.Should().Be("[ Write Data By Identifier ---> 0xF184 ]");
        }

        [Fact]
        public void ServiceDescription_EcuReset_UsesSubFunctionName()
        {
            var entry = new UdsLogEntry
            {
                Service = "0x11",
                RequestData = "02 11 01 CC CC CC CC CC"
            };

            entry.ServiceDescription.Should().Be("[ ECU Reset ---> 硬复位 ]");
            entry.SubFunctionDisplay.Should().Be("---> 硬复位");
        }

        [Fact]
        public void ServiceDescription_ReadDtcInformation_MatchesComboSubFunctionText()
        {
            // 0x19 子功能文案与左侧下拉框同源（UdsServiceRegistry），第二列须逐字一致
            var entry = new UdsLogEntry
            {
                Service = "0x19",
                RequestData = "02 19 0A CC CC CC CC CC"
            };

            entry.ServiceDescription.Should().Be("[ Read DTC Information ---> 报告支持的DTC ]");
            entry.SubFunctionDisplay.Should().Be("---> 报告支持的DTC");
        }

        [Fact]
        public void ServiceDescription_RoutineControl_ShowsRoutineIdOnly()
        {
            // 实测多帧请求：首帧 10 44（总长 68），净荷 31 01 02 02 + 64 字节参数
            var entry = new UdsLogEntry
            {
                Service = "0x31",
                RequestData = "10 44 31 01 02 02 00 00 00 00 00 00 00 00"
            };

            entry.ServiceDescription.Should().Be("[ Routine Control ---> 0x0202 ]");
            entry.SubFunctionDisplay.Should().Be("---> 0x0202",
                "第二列只展示例程标识符，不带「启动例程」等子功能提示语");
        }

        [Fact]
        public void ServiceDescription_ClearDiagnosticInformation_ShowsGroupOfDtc()
        {
            // 单帧 04 14 FF FF FF：groupOfDTC = 0xFFFFFF（所有 DTC 组）
            var entry = new UdsLogEntry
            {
                Service = "0x14",
                RequestData = "04 14 FF FF FF CC CC CC"
            };

            entry.ServiceDescription.Should().Be("[ Clear Diagnostic Information ---> 0xFFFFFF - 清除全组DTC ]");
            entry.SubFunctionDisplay.Should().Be("---> 0xFFFFFF - 清除全组DTC");
        }

        [Fact]
        public void ServiceDescription_ClearDiagnosticInformation_CustomGroupShowsHexOnly()
        {
            var entry = new UdsLogEntry
            {
                Service = "0x14",
                RequestData = "04 14 12 34 56 CC CC CC"
            };

            entry.ServiceDescription.Should().Be("[ Clear Diagnostic Information ---> 0x123456 ]");
            entry.SubFunctionDisplay.Should().Be("---> 0x123456");
        }

        [Fact]
        public void ServiceDescription_ClearDiagnosticInformation_WithoutGroup_FallsBackToServiceName()
        {
            // 只有 SID（异常/截断报文）时无法展示组标识，回退为仅服务名
            var entry = new UdsLogEntry
            {
                Service = "0x14",
                RequestData = "01 14 CC CC CC CC CC CC"
            };

            entry.ServiceDescription.Should().Be("[ Clear Diagnostic Information ]");
            entry.SubFunctionDisplay.Should().BeEmpty();
        }

        [Fact]
        public void ServiceDescription_RoutineControl_WithPreset_MatchesComboDisplayText()
        {
            // 0x31 预设与左侧下拉框同源：DataIdentifier + DidDescription
            var catalog = new ParameterNameCatalog(new UdsParameterPresetConfig
            {
                Service0x31 = new List<UdsWriteParameterPresetJson>
                {
                    new UdsWriteParameterPresetJson
                    {
                        DataIdentifier = new UdsDataIdentifierJson
                        {
                            DataIdentifier = "0x0202",
                            DidDescription = "电池包自检"
                        }
                    }
                }
            });

            var entry = new UdsLogEntry
            {
                Service = "0x31",
                RequestData = "05 31 01 02 02 CC CC CC",
                NameCatalog = catalog
            };

            // 与 ComboBox 的 DisplayWithDid（「0x0202 - 电池包自检」）完全一致
            entry.ServiceDescription.Should().Be("[ Routine Control ---> 0x0202 - 电池包自检 ]");
            entry.SubFunctionDisplay.Should().Be("---> 0x0202 - 电池包自检");
        }

        [Fact]
        public void ServiceDescription_SameIdentifier_DifferentServices_UsesOwnName()
        {
            // 同一标识符 0x0202 同时作为 DID 与 RID，两服务名称互不覆盖
            var catalog = new ParameterNameCatalog(new UdsParameterPresetConfig
            {
                Service0x22 = new List<UdsParameterPresetJson>
                {
                    new UdsParameterPresetJson
                    {
                        DataIdentifier = new UdsDataIdentifierJson
                        {
                            DataIdentifier = "0202",
                            DidDescription = "DID名称"
                        }
                    }
                },
                Service0x31 = new List<UdsWriteParameterPresetJson>
                {
                    new UdsWriteParameterPresetJson
                    {
                        DataIdentifier = new UdsDataIdentifierJson
                        {
                            DataIdentifier = "0202",
                            DidDescription = "例程名称"
                        }
                    }
                }
            });

            var readDid = new UdsLogEntry
            {
                Service = "0x22",
                RequestData = "22 02 02",
                NameCatalog = catalog
            };
            var routine = new UdsLogEntry
            {
                Service = "0x31",
                RequestData = "05 31 01 02 02 CC CC CC",
                NameCatalog = catalog
            };

            readDid.ServiceDescription.Should().Be("[ Read Data By Identifier ---> 0x0202 - DID名称 ]");
            routine.ServiceDescription.Should().Be("[ Routine Control ---> 0x0202 - 例程名称 ]");
        }

        [Fact]
        public void ServiceDescription_FreezesAfterFirstRead_IgnoresLaterCatalogReload()
        {
            var catalog = new ParameterNameCatalog(new UdsParameterPresetConfig
            {
                Service0x31 = new List<UdsWriteParameterPresetJson>
                {
                    new UdsWriteParameterPresetJson
                    {
                        DataIdentifier = new UdsDataIdentifierJson { DataIdentifier = "0202", DidDescription = "旧名称" }
                    }
                }
            });

            var entry = new UdsLogEntry
            {
                Service = "0x31",
                RequestData = "05 31 01 02 02 CC CC CC",
                NameCatalog = catalog
            };
            entry.ServiceDescription.Should().Be("[ Routine Control ---> 0x0202 - 旧名称 ]");

            // 模拟运行中重载配置：新目录对后续日志生效，但历史行必须保持发送时刻的描述
            var reloaded = new ParameterNameCatalog(new UdsParameterPresetConfig
            {
                Service0x31 = new List<UdsWriteParameterPresetJson>
                {
                    new UdsWriteParameterPresetJson
                    {
                        DataIdentifier = new UdsDataIdentifierJson { DataIdentifier = "0202", DidDescription = "新名称" }
                    }
                }
            });
            reloaded.Describe(0x31, 0x0202).Should().Be("新名称", "确认新配置已生效，仅历史行保持旧描述");

            entry.ServiceDescription.Should().Be("[ Routine Control ---> 0x0202 - 旧名称 ]");
            entry.SubFunctionDisplay.Should().Be("---> 0x0202 - 旧名称");
        }

        [Fact]
        public void ServiceDescription_Recomputes_WhenRequestDataChanges()
        {
            var entry = new UdsLogEntry { Service = "0x31" };
            entry.ServiceDescription.Should().Be("[ Routine Control ]", "先发生一次读取并冻结");

            entry.RequestData = "05 31 01 02 02 CC CC CC";
            entry.ServiceDescription.Should().Be("[ Routine Control ---> 0x0202 ]",
                "报文更新须使快照失效，避免显示旧内容");
        }

        [Fact]
        public void ServiceDescription_RoutineControl_StopRoutine_ClassicSingleFrame()
        {
            var entry = new UdsLogEntry
            {
                Service = "0x31",
                RequestData = "05 31 02 02 02 CC CC CC"
            };

            entry.ServiceDescription.Should().Be("[ Routine Control ---> 0x0202 ]");
        }

        [Fact]
        public void ServiceDescription_RoutineControl_WithoutRoutineId_FallsBackToSubFunction()
        {
            // 仅 SID + 子功能（RID 缺字节），不应把 CC 填充误当例程标识符
            var entry = new UdsLogEntry
            {
                Service = "0x31",
                RequestData = "01 31 03 CC CC CC CC CC"
            };

            entry.ServiceDescription.Should().Be("[ Routine Control ---> 请求例程结果 ]");
        }

        // ──────────────── 0x22 正响应右侧解析面板（2026-10-30） ────────────────

        [Fact]
        public void ResponseDetailLines_ReadDataByIdentifierPositive_ShowsLengthHexAndAscii()
        {
            var entry = new UdsLogEntry
            {
                Service = "0x22",
                IsPositive = true,
                ResponsePayload = "62 F1 95 53 31 30 30 2E 30 30 36 00",
            };

            entry.ResponseDetailLines.Should().Be(
                "--->Length: 9 Byte\n" +
                "--->0: 53 31 30 30 2E 30 30 36 | S100.006\n" +
                "--->8: 00                      | .");
            entry.HasResponseDetail.Should().BeTrue();
        }

        [Fact]
        public void ResponseDetailLines_NegativeResponse_ShowsNrcCodeAndDescription()
        {
            var entry = new UdsLogEntry
            {
                Service = "0x22",
                Status = UdsResponseStatus.Negative,
                NrcCode = 0x31,
                ResponsePayload = "7F 22 31",
            };

            entry.ResponseDetailLines.Should().Be("-->NRC:0x31\n-->请求超出范围");
            entry.HasResponseDetail.Should().BeTrue();
        }

        [Fact]
        public void ResponseDetailLines_NegativeWithoutNrcCode_ReturnsEmpty()
        {
            var entry = new UdsLogEntry
            {
                Service = "0x22",
                Status = UdsResponseStatus.Negative,
                NrcCode = null,
            };

            entry.ResponseDetailLines.Should().BeEmpty("缺少 NRC 码时无解析内容");
            entry.HasResponseDetail.Should().BeFalse();
        }

        [Fact]
        public void ResponseDetailLines_OtherServicePositive_ReturnsEmpty()
        {
            var entry = new UdsLogEntry
            {
                Service = "0x10",
                IsPositive = true,
                ResponsePayload = "50 03 00 32 01 F4",
            };

            entry.ResponseDetailLines.Should().BeEmpty("仅 0x22 读数据服务呈现解析面板");
        }

        // ──────────────── 0x19 读 DTC 解析（2026-11-05） ────────────────

        [Fact]
        public void ResponseDetailLines_19_0A_Positive_ListsAllDtcsInRequiredFormat()
        {
            var entry = new UdsLogEntry
            {
                Service = "0x19",
                IsPositive = true,
                ResponsePayload = "59 0A AD 91 1A 11 00 91 1B 11 00 91 1B 12 00",
            };

            entry.ResponseDetailLines.Should().Be(
                "--->Status Mask: Request=N/A | Availability=0b10101101\n" +
                "--->DTC Number:3\n" +
                "$911A11 00 ### 未定义的故障码 ###\n" +
                "$911B11 00 ### 未定义的故障码 ###\n" +
                "$911B12 00 ### 未定义的故障码 ###");
        }

        [Fact]
        public void ResponseDetailLines_19_02_ListsDtcsWithStatusMaskLine()
        {
            // 59 02 <availabilityMask> <DTC 3B + status 1B>...
            var entry = new UdsLogEntry
            {
                Service = "0x19",
                RequestData = "03 19 02 08 CC CC CC CC",
                IsPositive = true,
                ResponsePayload = "59 02 AD 91 1A 11 08",
            };

            entry.ResponseDetailLines.Should().Be(
                "--->Status Mask: Request=0x08 | Availability=0b10101101\n" +
                "--->DTC Number:1\n" +
                "$911A11 08 ### 未定义的故障码 ###");
        }

        [Fact]
        public void ResponseDetailLines_19_01_NumberOfDtcByStatusMask_ParsesMasksFormatAndCount()
        {
            // 请求 19 01 <statusMask>；响应 59 01 <availabilityMask> <formatId> <DTCNumber 2B>
            var entry = new UdsLogEntry
            {
                Service = "0x19",
                RequestData = "03 19 01 FF CC CC CC CC",
                IsPositive = true,
                ResponsePayload = "59 01 AD 00 00 03",
            };

            entry.ResponseDetailLines.Should().Be(
                "--->Status Mask: Request=0xFF | Availability=0b10101101\n" +
                "--->DTC Format:ISO 14229 (UDS) (0x00)\n" +
                "--->DTC Number:3");
        }

        [Fact]
        public void ResponseDetailLines_19_01_WithoutRequest_ShowsNaRequestMask()
        {
            var entry = new UdsLogEntry
            {
                Service = "0x19",
                IsPositive = true,
                ResponsePayload = "59 01 AD 02 00 00",
            };

            entry.ResponseDetailLines.Should().Be(
                "--->Status Mask: Request=N/A | Availability=0b10101101\n" +
                "--->DTC Format:SAE J1939 (0x02)\n" +
                "--->DTC Number:0");
        }

        [Fact]
        public void ResponseDetailLines_19_PositiveWithoutRecords_ReturnsZeroCount()
        {
            var entry = new UdsLogEntry
            {
                Service = "0x19",
                IsPositive = true,
                ResponsePayload = "59 0A AD",
            };

            entry.ResponseDetailLines.Should().Be(
                "--->Status Mask: Request=N/A | Availability=0b10101101\n" +
                "--->DTC Number:0");
        }

        [Fact]
        public void ResponseDetailLines_19_06_ExtendedDataRecord_IsNotDtcRecordList()
        {
            // 0x06 返回扩展数据记录（59 06 DTC status 记录号 数据…），
            // 不是 4 字节 DTCAndStatusRecord 列表；按 (len-3)/4 统计会把记录数据误判为 DTC
            var entry = new UdsLogEntry
            {
                Service = "0x19",
                IsPositive = true,
                ResponsePayload =
                    "59 06 91 1A 11 00 01 10 20 30 40 50 60 70 80 90 A0 B0 C0 D0",
            };

            entry.ResponseDetailLines.Should().BeEmpty("0x19 06 不是 DTCAndStatusRecord 列表");
        }

        [Fact]
        public void ResponseDetailLines_19_0A_WithSprBit_StillListsDtcs()
        {
            // 子功能 0x8A = 0x0A | 0x80（SPR 位），统计前应剥离 0x80
            var entry = new UdsLogEntry
            {
                Service = "0x19",
                IsPositive = true,
                ResponsePayload = "59 8A AD 91 1A 11 00",
            };

            entry.ResponseDetailLines.Should().Be(
                "--->Status Mask: Request=N/A | Availability=0b10101101\n" +
                "--->DTC Number:1\n" +
                "$911A11 00 ### 未定义的故障码 ###");
        }

        [Fact]
        public void ResponseDetailLines_DtcDescriptionWithNewline_IsFlattenedToSingleLine()
        {
            // 配置中 FaultType 常见「英文\n中文」两行写法；日志解析区每条 DTC 必须单行
            DtcDescriptionCatalog.Update(new[]
            {
                new DtcDescriptionEntry
                {
                    Code = "911A11",
                    Name = "部件故障",
                    FaultType = "Component Failure\n部件故障"
                }
            });

            try
            {
                var entry = new UdsLogEntry
                {
                    Service = "0x19",
                    IsPositive = true,
                    ResponsePayload = "59 0A AD 91 1A 11 00",
                };

                entry.ResponseDetailLines.Should().Be(
                    "--->Status Mask: Request=N/A | Availability=0b10101101\n" +
                    "--->DTC Number:1\n" +
                    "$911A11 00 ### 部件故障（Component Failure 部件故障） ###");
            }
            finally
            {
                // 复位静态查表，避免影响其他用例
                DtcDescriptionCatalog.Update(Array.Empty<DtcDescriptionEntry>());
            }
        }

        [Fact]
        public void ResponseFrameRows_FdMultiFrame_EachFrameStartsWithCanIdAndLength_FlowControlNotIndented()
        {
            byte[] ff = new byte[64];
            ff[0] = 0x15; ff[1] = 0x57;
            byte[] fc = { 0x30, 0x00, 0x0A, 0x00, 0x00, 0x00, 0x00, 0x00 };
            byte[] cf = new byte[64];
            cf[0] = 0x21;

            var entry = new UdsLogEntry
            {
                FrameLogs = new List<IsoTpFrameLog>
                {
                    new() { Direction = IsoTpFrameDirection.Receive, CanId = 0x7A5, Kind = IsoTpFrameKind.FirstFrame, RawData = ff },
                    new() { Direction = IsoTpFrameDirection.Send, CanId = 0x725, Kind = IsoTpFrameKind.FlowControl, RawData = fc },
                    new() { Direction = IsoTpFrameDirection.Receive, CanId = 0x7A5, Kind = IsoTpFrameKind.ConsecutiveFrame, RawData = cf },
                }
            };

            var rows = entry.ResponseFrameRows;

            // 64B 帧 = 8 行；首帧 8 行 + 流控 1 行 + 连续帧 8 行
            rows.Should().HaveCount(17);

            // 首帧首行必须自带 CAN ID 与帧长，且从行首开始（无前导缩进）
            rows[0].Text.Should().Be("7A5 40 15 57 00 00 00 00 00 00");
            rows[0].Text.Should().StartWith("7A5 40");
            rows[0].IsTx.Should().BeFalse();

            // 流控帧独立成行：自带 TX CAN ID 与帧长，且与首帧行左对齐（无前导空格）
            rows[8].Text.Should().Be("725 08 30 00 0A 00 00 00 00 00");
            rows[8].IsTx.Should().BeTrue();

            // 连续帧首行同样自带 CAN ID 与帧长
            rows[9].Text.Should().StartWith("7A5 40 21 ");
            rows[9].IsTx.Should().BeFalse();
        }

        [Fact]
        public void ResponseFrameRows_ResponsePendingSegment_FlaggedAndKept()
        {
            byte[] pending = { 0x03, 0x7F, 0x22, 0x78, 0x00, 0x00, 0x00, 0x00 };
            byte[] positive = { 0x04, 0x62, 0xF1, 0x90, 0x01, 0x00, 0x00, 0x00 };
            var entry = new UdsLogEntry
            {
                ResponseData = "03 7F 22 78 04 62 F1 90 01",
                FrameLogs = new List<IsoTpFrameLog>
                {
                    new() { Direction = IsoTpFrameDirection.Receive, CanId = 0x7E8, Kind = IsoTpFrameKind.ClassicSingleFrame, RawData = pending },
                    new() { Direction = IsoTpFrameDirection.Receive, CanId = 0x7E8, Kind = IsoTpFrameKind.ClassicSingleFrame, RawData = positive },
                }
            };

            var rows = entry.ResponseFrameRows;

            rows.Should().HaveCount(2);
            rows[0].Text.Should().Contain("7F 22 78");
            rows[0].IsResponsePending.Should().BeTrue("0x78 中间响应段以中性色单独标记");
            rows[1].IsResponsePending.Should().BeFalse("最终正响应不标记为中间响应");
        }
    }
}
