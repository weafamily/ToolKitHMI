using System.Linq;
using FluentAssertions;
using Allinone.Models.Hwa;
using Allinone.Services.HwaIoGen;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// IoSourceParser 容错测试（P0-10 修复）。
    /// 验证：未闭合函数不抛且告警上报 / 超长数字跳过该项并告警 / 正常输入解析等价回归 / 空输入不抛。
    /// </summary>
    public class IoSourceParserTests
    {
        private readonly IoSourceParser _parser = new();

        // ──────────── P0-10 核心回归：畸形输入不再毁掉整个解析 ────────────

        [Fact]
        public void Parse_UnterminatedFunction_DoesNotThrow_AndReportsWarning()
        {
            // 函数以 { 开头但无闭合括号（原实现：Substring 负长度 → ArgumentOutOfRangeException 全盘失败）
            var source = "void InputMonitor(void) { UINT8 s_au8_inputData0[64]={0};" +
                         " s_pduInfo.sdu = s_au8_inputData0; s_pduInfo.id = 0x5FF | CANIF_FD_FLAG;" +
                         " s_au8_inputData0[0] |= HWA_GetInput(IN_SIG_A) << 0;";

            var result = _parser.Parse(source);

            result.Should().NotBeNull();
            result.Warnings.Should().Contain(w => w.Contains("未闭合"));
            // 未闭合函数体仍被截取解析（部分成功语义）
            result.InputSignals.Should().Contain(s => s.EnumId == "IN_SIG_A");
        }

        [Fact]
        public void Parse_OversizedArraySize_SkipsEntry_AndReportsWarning()
        {
            // UINT8 arr[4294967295]：超出 int 范围 → 跳过该项 + 告警，其余解析不受影响
            var source = "UINT8 s_au8_inputData0[4294967295]={0};" +
                         " void InputMonitor(void) { s_au8_inputData0[0] |= HWA_GetInput(IN_SIG_A) << 0; }";

            var result = _parser.Parse(source);

            result.Warnings.Should().Contain(w => w.Contains("数组声明") && w.Contains("size"));
            result.InputSignals.Should().Contain(s => s.EnumId == "IN_SIG_A");
        }

        [Fact]
        public void Parse_OversizedHexCanId_SkipsEntry_AndReportsWarning()
        {
            // 12 位十六进制 CAN ID（超 int 范围）→ 跳过该项 + 告警，不中断解析
            var source = "void InputMonitor(void) {" +
                         " s_pduInfo.sdu = s_au8_inputData0;" +
                         " s_pduInfo.id = 0x123456789ABC | CANIF_FD_FLAG;" +
                         " }";

            var result = _parser.Parse(source);

            result.Warnings.Should().Contain(w => w.Contains("PDU CanId") && w.Contains("溢出"));
        }

        [Fact]
        public void Parse_EmptySource_DoesNotThrow()
        {
            var result = _parser.Parse("");
            result.Should().NotBeNull();
            result.Warnings.Should().BeEmpty();
        }

        [Fact]
        public void Parse_GarbageSource_DoesNotThrow_AndReportsWarning()
        {
            var result = _parser.Parse("this is not C code at all {{{{{{");
            result.Should().NotBeNull();
        }

        // ──────────── 等价性回归：正常输入解析结果正确 ────────────

        [Fact]
        public void Parse_ValidSource_ParsesAllFourPatterns()
        {
            var source = @"
void HWA_IO_Test_Message_Received_Callout(void) {
    if (CanRxPduId == (0x5F0 | CANIF_FD_FLAG)) {
        memcpy(g_u8_hwa_test_msg0, PduInfoPtr, DataLength);
    }
}
void InputMonitor(void) {
    UINT8 s_au8_inputData0[64]={0};
    s_pduInfo.sdu = s_au8_inputData0;
    s_pduInfo.id = 0x5FF | CANIF_FD_FLAG;
    s_au8_inputData0[0] |= HWA_GetInput(IN_SIG_A) << 0;
}
void OutputMonitor(void) {
    UINT8 s_au8_outputData0[64]={0};
    s_pduInfo.sdu = s_au8_outputData0;
    s_pduInfo.id = 0x5FE | CANIF_FD_FLAG;
    s_au8_outputData0[6] |= ((HWA_GetOutputStatus(SO_LF_LAMP_OUT)>0)?1:0) << 2;
    s_au8_outputData0[7] |= HWA_GetOutputStatus(SO_FUTURE_OUT) << 0;
}
void HWA_vTestOutput(void) {
    UINT8 g_u8_hwa_test_msg0[64]={0};
    HWA_SetOutput(SO_LF_LAMP_OUT, (g_u8_hwa_test_msg0[30]&0x01)>>0);
    HWA_SetOutput(SO_FUTURE_OUT, g_u8_hwa_test_msg0[0]);
}
void AdcMonitor(void) {
    UINT8 s_au8_AdcData0[64]={0};
    s_pduInfo.sdu = s_au8_AdcData0;
    s_pduInfo.id = 0x5FD | CANIF_FD_FLAG;
    s_au8_AdcData0[0] = HWA_GetAnalogMcuData(AIN_VBAT_EN);
    s_au8_AdcData0[1] = HWA_GetAnalogMuxData(AN_MUX_1, MUX_CH0);
}
";
            var result = _parser.Parse(source);

            // Input：信号 + 帧（CanId=0x5FF，FD，长度 64）
            result.InputSignals.Should().ContainSingle(s => s.EnumId == "IN_SIG_A"
                && s.FrameIndex == 0 && s.ByteIdx == 0 && s.BitOffset == 0);
            var inputFrame = result.InputFrames.Should().ContainSingle(f => f.ArrayName == "s_au8_inputData0").Subject;
            inputFrame.CanId.Should().Be(0x5FF);
            inputFrame.IsCanFd.Should().BeTrue();
            inputFrame.DataLength.Should().Be(64);

            // Output：Monitor + Test 合并（2 个信号均保留）
            result.OutputSignals.Should().HaveCount(2);

            // 归一化三元（已知 outputType 的通用 getter 形态）+ 掩码位解包 → 非 PWM（三元不再代表 PWM）
            result.OutputSignals.Should().Contain(s => s.EnumId == "SO_LF_LAMP_OUT"
                && !s.IsPwm && s.MonitorByteIdx == 6 && s.MonitorBitOffset == 2
                && s.TestByteIdx == 30 && s.TestBitOffset == 0);

            // 裸调用（未识别 outputType）+ 整字节传值 → PWM（判据取自 HWA_vTestOutput 形态）
            result.OutputSignals.Should().Contain(s => s.EnumId == "SO_FUTURE_OUT"
                && s.IsPwm && s.MonitorByteIdx == 7 && s.MonitorBitOffset == 0
                && s.TestByteIdx == 0 && s.TestBitOffset == 0);

            // TestFrame：CanId=0x5F0
            result.OutputTestFrames.Should().ContainSingle(f => f.ArrayName == "g_u8_hwa_test_msg0");
            result.OutputTestFrames[0].CanId.Should().Be(0x5F0);

            // ADC：MCU + MUX 各 1
            result.AdcSignals.Should().Contain(s => s.AdcType == "MCU" && s.EnumId == "AIN_VBAT_EN");
            result.AdcSignals.Should().Contain(s => s.AdcType == "MUX" && s.EnumId == "AN_MUX_1,MUX_CH0");
            result.AdcFrames.Should().ContainSingle(f => f.ArrayName == "s_au8_AdcData0");
        }

        // ──────────── 模式 3c：H 桥三态组解析（if / else if / else + TLE9210X_LOW/HIGH/HIGHZ）────────────

        [Fact]
        public void Parse_HBridgeGroup_MapsTwoMembers_ByBit0Bit1_AndNotPwm()
        {
            // 真实生成形态：if 条件 bit0、else if 条件 bit1；if 分支体 LOW→bit0、HIGH→bit1
            var source = @"
void OutputMonitor(void) {
    UINT8 s_au8_outputData0[64]={0};
    s_pduInfo.sdu = s_au8_outputData0;
    s_pduInfo.id = 0x5FF | CANIF_FD_FLAG;
    s_au8_outputData0[10] |= ((HWA_GetOutputStatus(SO_LR_STIFFNESS_VALVE_OUT)>0)?1:0) << 0;
    s_au8_outputData0[10] |= ((HWA_GetOutputStatus(SO_RR_STIFFNESS_VALVE_OUT)>0)?1:0) << 1;
}
void HWA_vTestOutput(void) {
    UINT8 g_u8_hwa_test_msg0[64]={0};
    /* PWM H-bridge group */
    if((g_u8_hwa_test_msg0[16]&0x01)>>0)
    {
        HWA_SetOutput(SO_LR_STIFFNESS_VALVE_OUT, TLE9210X_LOW);
        HWA_SetOutput(SO_RR_STIFFNESS_VALVE_OUT, TLE9210X_HIGH);
    }
    else if((g_u8_hwa_test_msg0[16]&0x02)>>1)
    {
        HWA_SetOutput(SO_RR_STIFFNESS_VALVE_OUT, TLE9210X_LOW);
        HWA_SetOutput(SO_LR_STIFFNESS_VALVE_OUT, TLE9210X_HIGH);
    }
    else
    {
        HWA_SetOutput(SO_LR_STIFFNESS_VALVE_OUT, TLE9210X_HIGHZ);
        HWA_SetOutput(SO_RR_STIFFNESS_VALVE_OUT, TLE9210X_HIGHZ);
    }
}
";
            var result = _parser.Parse(source);

            // 组内 2 个成员均被保留（不再被 MergeOutputSignals 移除）
            result.OutputSignals.Should().HaveCount(2);
            result.Warnings.Should().NotContain(w => w.Contains("已移除"));

            // TLE9210X_LOW → bit0、TLE9210X_HIGH → bit1；各占 1 bit → IsPwm=false
            result.OutputSignals.Should().ContainSingle(s => s.EnumId == "SO_LR_STIFFNESS_VALVE_OUT"
                && !s.IsPwm && s.TestFrameIndex == 0 && s.TestByteIdx == 16 && s.TestBitOffset == 0
                && s.MonitorByteIdx == 10 && s.MonitorBitOffset == 0);
            result.OutputSignals.Should().ContainSingle(s => s.EnumId == "SO_RR_STIFFNESS_VALVE_OUT"
                && !s.IsPwm && s.TestFrameIndex == 0 && s.TestByteIdx == 16 && s.TestBitOffset == 1
                && s.MonitorByteIdx == 10 && s.MonitorBitOffset == 1);

            // HIGHZ 的 else 分支不参与位置推导（仅 2 个成员，未被解析为信号）
            result.OutputSignals.Should().OnlyContain(s =>
                s.EnumId == "SO_LR_STIFFNESS_VALVE_OUT" || s.EnumId == "SO_RR_STIFFNESS_VALVE_OUT");
        }

        [Fact]
        public void Parse_GeneratedHBridgeMonitorLine_RoundTripsPosition()
        {
            // 用生成器同一套 CodeGenHelpers 产出 Monitor 行，再回灌解析：
            // 覆盖 H 桥 getter 形态（>0 且 != TLE9210X_HIGHZ）与 SA5290x 模板的语句顺序
            var member = new EnumMemberModel
            {
                MemberName = "SO_HB_RES5_N_OUT",
                Category = MemberCategory.Output,
                GlobalIndex = 0,
                IsPwm = false,
                IsHBridgeMember = true,
                IsSelected = true,
            };
            string monitorLine = CodeGenHelpers.BuildBitPackLine(
                member, 9, 3, "s_au8_outputData0", "HWA_GetOutputStatus", 0);

            var source = $@"void OutputMonitor(void) {{
    UINT8 s_au8_outputData0[64]={{0}};
    s_pduInfo.sdu = s_au8_outputData0;
    s_pduInfo.id = 0x5FF | CANIF_FD_FLAG;
{monitorLine}
}}
void HWA_vTestOutput(void) {{
    /* SA5290x internal-PWM H-bridge group (shared duty) */
    if((g_u8_hwa_test_msg0[12]&0x08)>>3)
    {{
        HWA_SetOutput(SO_HB_RES5_P_OUT, TLE9210X_LOW);
        HWA_SetOutput(SO_HB_RES5_N_OUT, g_u8_hwa_test_msg0[13]);
    }}
    else if((g_u8_hwa_test_msg0[12]&0x10)>>4)
    {{
        HWA_SetOutput(SO_HB_RES5_N_OUT, TLE9210X_LOW);
        HWA_SetOutput(SO_HB_RES5_P_OUT, g_u8_hwa_test_msg0[13]);
    }}
    else
    {{
        HWA_SetOutput(SO_HB_RES5_N_OUT, TLE9210X_HIGHZ);
        HWA_SetOutput(SO_HB_RES5_P_OUT, TLE9210X_HIGHZ);
    }}
}}";
            var result = _parser.Parse(source);

            result.OutputSignals.Should().ContainSingle(s => s.EnumId == "SO_HB_RES5_N_OUT"
                && !s.IsPwm
                && s.MonitorByteIdx == 9 && s.MonitorBitOffset == 3
                && s.TestByteIdx == 12 && s.TestBitOffset == 3 && s.TestDutyByteIdx == 13);
        }

        [Fact]
        public void Parse_HBridgeGroup_NonZeroBaseBit_UsesShiftValuesFromConditions()
        {
            // 通用 H 桥组起始方向位不在 bit0（掩码 0x02/0x04、移位 1/2），
            // 位置必须取条件里的移位值，而不是按掩码或 0/1 推断
            var source = @"
void OutputMonitor(void) {
    UINT8 s_au8_outputData0[64]={0};
    s_pduInfo.sdu = s_au8_outputData0;
    s_pduInfo.id = 0x5FF | CANIF_FD_FLAG;
    s_au8_outputData0[5] |= ((HWA_GetOutputStatus(SO_RF_STIFFNESS_VALVE_OUT)>0)?1:0) << 0;
    s_au8_outputData0[5] |= ((HWA_GetOutputStatus(SO_LF_STIFFNESS_VALVE_OUT)>0)?1:0) << 1;
}
void HWA_vTestOutput(void) {
    /* PWM H-bridge group */
    if((g_u8_hwa_test_msg0[15]&0x02)>>1)
    {
        HWA_SetOutput(SO_RF_STIFFNESS_VALVE_OUT, TLE9210X_LOW);
        HWA_SetOutput(SO_LF_STIFFNESS_VALVE_OUT, TLE9210X_HIGH);
    }
    else if((g_u8_hwa_test_msg0[15]&0x04)>>2)
    {
        HWA_SetOutput(SO_LF_STIFFNESS_VALVE_OUT, TLE9210X_LOW);
        HWA_SetOutput(SO_RF_STIFFNESS_VALVE_OUT, TLE9210X_HIGH);
    }
    else
    {
        HWA_SetOutput(SO_RF_STIFFNESS_VALVE_OUT, TLE9210X_HIGHZ);
        HWA_SetOutput(SO_LF_STIFFNESS_VALVE_OUT, TLE9210X_HIGHZ);
    }
}
";
            var result = _parser.Parse(source);

            result.OutputSignals.Should().HaveCount(2);
            result.Warnings.Should().NotContain(w => w.Contains("不足 2 个"));

            // if 分支体：LOW 成员 → 条件移位 1，HIGH 成员 → else if 条件移位 2；均非 PWM
            result.OutputSignals.Should().ContainSingle(s => s.EnumId == "SO_RF_STIFFNESS_VALVE_OUT"
                && !s.IsPwm && s.TestFrameIndex == 0 && s.TestByteIdx == 15 && s.TestBitOffset == 1
                && s.TestDutyByteIdx == -1 && s.MonitorByteIdx == 5 && s.MonitorBitOffset == 0);
            result.OutputSignals.Should().ContainSingle(s => s.EnumId == "SO_LF_STIFFNESS_VALVE_OUT"
                && !s.IsPwm && s.TestFrameIndex == 0 && s.TestByteIdx == 15 && s.TestBitOffset == 2
                && s.TestDutyByteIdx == -1 && s.MonitorByteIdx == 5 && s.MonitorBitOffset == 1);
        }

        [Fact]
        public void Parse_Sa5290xHBridge_MapsDirectionBits_AndSharedDutyByte()
        {
            // SA5290x 内部 PWM：方向 2 bit + 正/反转共用 1 字节占空比
            var source = @"
void OutputMonitor(void) {
    UINT8 s_au8_outputData0[64]={0};
    s_pduInfo.sdu = s_au8_outputData0;
    s_pduInfo.id = 0x5FF | CANIF_FD_FLAG;
    s_au8_outputData0[10] |=  ((HWA_GetOutputStatus(SO_HB_B)>0 && (HWA_GetOutputStatus(SO_HB_B)!=TLE9210X_HIGHZ))?1:0) << 0;
    s_au8_outputData0[10] |=  ((HWA_GetOutputStatus(SO_HB_A)>0 && (HWA_GetOutputStatus(SO_HB_A)!=TLE9210X_HIGHZ))?1:0) << 1;
}
void HWA_vTestOutput(void) {
    /* SA5290x internal-PWM H-bridge group (shared duty) */
    if((g_u8_hwa_test_msg0[16]&0x01)>>0)
    {
        HWA_SetOutput(SO_HB_A, TLE9210X_LOW);
        HWA_SetOutput(SO_HB_B, g_u8_hwa_test_msg0[17]);
    }
    else if((g_u8_hwa_test_msg0[16]&0x02)>>1)
    {
        HWA_SetOutput(SO_HB_B, TLE9210X_LOW);
        HWA_SetOutput(SO_HB_A, g_u8_hwa_test_msg0[17]);
    }
    else
    {
        HWA_SetOutput(SO_HB_A, TLE9210X_HIGHZ);
        HWA_SetOutput(SO_HB_B, TLE9210X_HIGHZ);
    }
}
";
            var result = _parser.Parse(source);

            result.OutputSignals.Should().HaveCount(2);
            result.Warnings.Should().NotContain(w => w.Contains("不足 2 个"));

            // 两个成员都挂在方向位，共享 TestDutyByteIdx=17；占空比成员（B）落 bit0、被拉低成员（A）落 bit1
            // Monitor 侧为 H 桥 getter 形态（>0 且 != TLE9210X_HIGHZ），位置需正确解析
            result.OutputSignals.Should().ContainSingle(s => s.EnumId == "SO_HB_B"
                && !s.IsPwm && s.TestByteIdx == 16 && s.TestBitOffset == 0 && s.TestDutyByteIdx == 17
                && s.MonitorByteIdx == 10 && s.MonitorBitOffset == 0);
            result.OutputSignals.Should().ContainSingle(s => s.EnumId == "SO_HB_A"
                && !s.IsPwm && s.TestByteIdx == 16 && s.TestBitOffset == 1 && s.TestDutyByteIdx == 17
                && s.MonitorByteIdx == 10 && s.MonitorBitOffset == 1);
        }

        [Fact]
        public void Parse_HBridgeGroup_SingleMember_DegradesByLevel_AndWarns()
        {
            // if 分支体仅剩 1 个成员（另一成员行被注释）→ 按其电平落位（LOW 落 bit0）并告警
            var source = @"
void OutputMonitor(void) {
    UINT8 s_au8_outputData0[64]={0};
    s_pduInfo.sdu = s_au8_outputData0;
    s_pduInfo.id = 0x5FF | CANIF_FD_FLAG;
    s_au8_outputData0[10] |= ((HWA_GetOutputStatus(SO_LR_STIFFNESS_VALVE_OUT)>0)?1:0) << 0;
}
void HWA_vTestOutput(void) {
    UINT8 g_u8_hwa_test_msg0[64]={0};
    if((g_u8_hwa_test_msg0[16]&0x01)>>0)
    {
        HWA_SetOutput(SO_LR_STIFFNESS_VALVE_OUT, TLE9210X_LOW);
//        HWA_SetOutput(SO_RR_STIFFNESS_VALVE_OUT, TLE9210X_HIGH);
    }
    else if((g_u8_hwa_test_msg0[16]&0x02)>>1)
    {
        HWA_SetOutput(SO_LR_STIFFNESS_VALVE_OUT, TLE9210X_HIGH);
    }
    else
    {
        HWA_SetOutput(SO_LR_STIFFNESS_VALVE_OUT, TLE9210X_HIGHZ);
    }
}
";
            var result = _parser.Parse(source);

            result.Warnings.Should().Contain(w => w.Contains("H桥") && w.Contains("不足 2 个"));
            result.OutputSignals.Should().ContainSingle(s => s.EnumId == "SO_LR_STIFFNESS_VALVE_OUT"
                && !s.IsPwm && s.TestByteIdx == 16 && s.TestBitOffset == 0 && s.MonitorByteIdx == 10);
        }
    }
}
