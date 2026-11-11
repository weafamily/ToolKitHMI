using System;
using System.Collections.Generic;
using System.Linq;
using Allinone.Models.Hwa;
using Allinone.Services.HwaIoGen;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// OutputLayoutPlanner 测试。
    /// 验证 HWA_vTestOutput 的布局单点规划：数字量位打包 / PWM 通道整字节强对齐 /
    /// H 桥（仅 DRV780X_PWM_OUT / SILM9210x_PWM_OUT / SA5290x_INTPWM_OUT，同芯片按 pinIndex 相邻奇偶通道配对）占 2 bit，
    /// 以及真实占用字节数（修正旧估算式在「数字量与 PWM 交替」场景下的欠分配）。
    /// </summary>
    public class OutputLayoutPlannerTests
    {
        private const int CanBytesPerFrame = 8;

        private static readonly IReadOnlyDictionary<string, DoutConfigModel> EmptyConfigs
            = new Dictionary<string, DoutConfigModel>();

        /// <summary>构造数字量 Output 成员</summary>
        private static EnumMemberModel Digital(string name, int globalIndex) => new()
        {
            MemberName = name,
            Category = MemberCategory.Output,
            GlobalIndex = globalIndex,
            IsPwm = false,
        };

        /// <summary>构造 PWM 通道 Output 成员（非 H 桥驱动类型，故走 PWM 通道分支）</summary>
        private static EnumMemberModel Pwm(string name, int globalIndex) => new()
        {
            MemberName = name,
            Category = MemberCategory.Output,
            GlobalIndex = globalIndex,
            IsPwm = true,
        };

        /// <summary>
        /// 构造 H 桥候选配置（默认 outputType = DRV780X_PWM_OUT；该类型与 SILM9210x_PWM_OUT、
        /// SA5290x_INTPWM_OUT 参与 H 桥分组）。
        /// <paramref name="portName"/> 为芯片选择器（分组键）；<paramref name="pinIndex"/> 为通道号
        /// （写入 DR780X_CHANNEL{n} 形式）；传 null 表示无通道号。
        /// </summary>
        private static DoutConfigModel HBridgeConfig(string portName, int? pinIndex = null,
            string outputType = "DRV780X_PWM_OUT") => new()
        {
            OutputType = outputType,
            PortName = portName,
            PinIndex = pinIndex.HasValue ? $"DR780X_CHANNEL_{pinIndex.Value}" : string.Empty,
        };

        [Fact]
        public void Plan_AllDigital_PacksBitsInSingleByte()
        {
            var members = new List<EnumMemberModel>
            {
                Digital("SO_D0", 0),
                Digital("SO_D1", 1),
                Digital("SO_D2", 2),
            };

            var plan = OutputLayoutPlanner.Plan(members, EmptyConfigs, CanBytesPerFrame);

            plan.TotalBytes.Should().Be(1);
            plan.FrameCount.Should().Be(1);
            plan.Entries.Should().HaveCount(3);
            plan.Entries.Select(e => (e.ByteIdx, e.BitIdx)).Should().Equal((0, 0), (0, 1), (0, 2));
            plan.Entries.Should().OnlyContain(e => e.Form == OutputLayoutForm.Digital);
        }

        [Fact]
        public void Plan_AllPwmChannels_EachOccupiesWholeByte()
        {
            var members = new List<EnumMemberModel>
            {
                Pwm("SO_P0", 0),
                Pwm("SO_P1", 1),
            };

            var plan = OutputLayoutPlanner.Plan(members, EmptyConfigs, CanBytesPerFrame);

            plan.TotalBytes.Should().Be(2);
            plan.FrameCount.Should().Be(1);
            plan.Entries.Should().OnlyContain(e => e.Form == OutputLayoutForm.PwmChannel && e.BitIdx == 0);
            plan.Entries.Select(e => e.ByteIdx).Should().Equal(0, 1);
        }

        [Fact]
        public void Plan_HBridgePair_SharesAdjacentBitsOfSameByte()
        {
            var members = new List<EnumMemberModel>
            {
                Pwm("SO_HB_A", 0),
                Pwm("SO_HB_B", 1),
            };
            var configs = new Dictionary<string, DoutConfigModel>
            {
                ["SO_HB_A"] = HBridgeConfig("DR780X_SEL_1", 1),
                ["SO_HB_B"] = HBridgeConfig("DR780X_SEL_1", 2),
            };

            var plan = OutputLayoutPlanner.Plan(members, configs, CanBytesPerFrame);

            plan.HBridgeGroups.Should().HaveCount(1);
            plan.HBridgeGroups[0].GroupKey.Should().Be("DR780X_SEL_1");
            plan.HBridgeGroups[0].MemberNames.Should().Equal("SO_HB_A", "SO_HB_B");
            plan.HBridgeGroups[0].ByteIdx.Should().Be(0);
            plan.HBridgeGroups[0].BitIdx.Should().Be(0);

            plan.Entries.Should().OnlyContain(e => e.Form == OutputLayoutForm.HBridge);
            plan.Entries.Select(e => (e.ByteIdx, e.BitIdx)).Should().Equal((0, 0), (0, 1));
            plan.Entries.Should().OnlyContain(e => e.GroupIndex == 0);
            plan.TotalBytes.Should().Be(1);
        }

        [Fact]
        public void Plan_InterleavedDigitalAndPwm_TotalBytesCountsDiscardedNibbles()
        {
            // 数字量与 PWM 通道各 6 个交替：PWM 前未满字节被丢弃，
            // 旧估算式 6 + ceil(6/8) = 7 字节，真实布局为 12 字节
            var members = new List<EnumMemberModel>();
            for (int i = 0; i < 6; i++)
            {
                members.Add(Digital($"SO_D{i}", i * 2));
                members.Add(Pwm($"SO_P{i}", i * 2 + 1));
            }

            var plan = OutputLayoutPlanner.Plan(members, EmptyConfigs, CanBytesPerFrame);

            plan.TotalBytes.Should().Be(12, "PWM 通道前强对齐会丢弃半字节，必须计入真实占用");
            plan.FrameCount.Should().Be(2, "12 字节在 CAN 帧长 8 下需 2 个数组");
            plan.Find("SO_P5")!.ByteIdx.Should().Be(11);
            plan.Find("SO_P5")!.BitIdx.Should().Be(0);
        }

        [Fact]
        public void Plan_HBridgeAtBit7_JumpsToNextByteWithoutCrossing()
        {
            var members = new List<EnumMemberModel>();
            for (int i = 0; i < 7; i++)
                members.Add(Digital($"SO_D{i}", i));

            members.Add(Pwm("SO_HB_A", 7));
            members.Add(Pwm("SO_HB_B", 8));

            var configs = new Dictionary<string, DoutConfigModel>
            {
                ["SO_HB_A"] = HBridgeConfig("DR780X_SEL_1", 1),
                ["SO_HB_B"] = HBridgeConfig("DR780X_SEL_1", 2),
            };

            var plan = OutputLayoutPlanner.Plan(members, configs, CanBytesPerFrame);

            // 第 7 个数字量占用 bit6 后光标停在 bit7，剩余 1 bit 不足以放 2 bit 组 → 整组跳到下一字节
            plan.Find("SO_HB_A")!.ByteIdx.Should().Be(1);
            plan.Find("SO_HB_A")!.BitIdx.Should().Be(0);
            plan.Find("SO_HB_B")!.BitIdx.Should().Be(1);
            plan.TotalBytes.Should().Be(2);
        }

        [Fact]
        public void Plan_PwmAfterSingleBit_PadsToNextByteBoundary()
        {
            var members = new List<EnumMemberModel>
            {
                Digital("SO_D0", 0),
                Pwm("SO_P0", 1),
            };

            var plan = OutputLayoutPlanner.Plan(members, EmptyConfigs, CanBytesPerFrame);

            plan.Find("SO_D0")!.ByteIdx.Should().Be(0);
            plan.Find("SO_P0")!.ByteIdx.Should().Be(1, "PWM 通道独占字节，前一个半字节被丢弃");
            plan.TotalBytes.Should().Be(2);
        }

        [Fact]
        public void Plan_TotalBytesExceedsFrame_SplitsIntoMultipleFrames()
        {
            var members = new List<EnumMemberModel>();
            for (int i = 0; i < 9; i++)
                members.Add(Pwm($"SO_P{i}", i));

            var plan = OutputLayoutPlanner.Plan(members, EmptyConfigs, CanBytesPerFrame);

            plan.TotalBytes.Should().Be(9);
            plan.FrameCount.Should().Be(2);
        }

        [Fact]
        public void Plan_UnselectedMembers_StillOccupyTheirSlots()
        {
            var members = new List<EnumMemberModel>
            {
                Digital("SO_D0", 0),
                Digital("SO_D1", 1),
                Digital("SO_D2", 2),
            };
            members[1].IsSelected = false;

            var plan = OutputLayoutPlanner.Plan(members, EmptyConfigs, CanBytesPerFrame);

            plan.Entries.Should().HaveCount(3);
            plan.Find("SO_D2")!.BitIdx.Should().Be(2, "未勾选成员仍占位序");
            plan.TotalBytes.Should().Be(1);
        }

        [Fact]
        public void Plan_NoMembers_ReturnsOneByteOneFrame()
        {
            var plan = OutputLayoutPlanner.Plan(new List<EnumMemberModel>(), EmptyConfigs, CanBytesPerFrame);

            plan.Entries.Should().BeEmpty();
            plan.HBridgeGroups.Should().BeEmpty();
            plan.TotalBytes.Should().Be(1);
            plan.FrameCount.Should().Be(1);
        }

        [Fact]
        public void Plan_HBridgeChipPins1And2_FormsHBridgeInPinOrder()
        {
            // 同芯片通道号 1、2 构成相邻奇偶对；组内顺序取通道号升序，与声明顺序无关
            var members = new List<EnumMemberModel>
            {
                Pwm("SO_HB_B", 0),
                Pwm("SO_HB_A", 1),
            };
            var configs = new Dictionary<string, DoutConfigModel>
            {
                ["SO_HB_A"] = HBridgeConfig("DR780X_SEL_1", 1),
                ["SO_HB_B"] = HBridgeConfig("DR780X_SEL_1", 2),
            };

            var plan = OutputLayoutPlanner.Plan(members, configs, CanBytesPerFrame);

            plan.HBridgeGroups.Should().HaveCount(1);
            plan.HBridgeGroups[0].MemberNames.Should().Equal("SO_HB_A", "SO_HB_B");
            plan.Find("SO_HB_B")!.BitIdx.Should().Be(1, "通道 2 为组内次成员，落在组首的相邻位");
        }

        [Fact]
        public void Plan_Sa5290xIntPwmPins7And8_AddsSharedDutyByte()
        {
            // SA5290x 内部 PWM：方向仍占 2 bit，另加 1 字节正/反转共用占空比（强对齐）
            var members = new List<EnumMemberModel>
            {
                Pwm("SO_HB_RES5_P_OUT", 0),
                Pwm("SO_HB_RES5_N_OUT", 1),
            };
            var configs = new Dictionary<string, DoutConfigModel>
            {
                ["SO_HB_RES5_P_OUT"] = HBridgeConfig("SA5290x_SEL_5", 7, "SA5290x_INTPWM_OUT"),
                ["SO_HB_RES5_N_OUT"] = HBridgeConfig("SA5290x_SEL_5", 8, "SA5290x_INTPWM_OUT"),
            };

            var plan = OutputLayoutPlanner.Plan(members, configs, CanBytesPerFrame);

            plan.HBridgeGroups.Should().HaveCount(1);
            plan.HBridgeGroups[0].MemberNames.Should().Equal("SO_HB_RES5_P_OUT", "SO_HB_RES5_N_OUT");
            plan.HBridgeGroups[0].IsDutyControlled.Should().BeTrue();
            plan.HBridgeGroups[0].DutyByteIdx.Should().Be(1);
            plan.Find("SO_HB_RES5_P_OUT")!.Form.Should().Be(OutputLayoutForm.HBridgeInternalDuty);
            plan.Find("SO_HB_RES5_P_OUT")!.ByteIdx.Should().Be(0);
            plan.Find("SO_HB_RES5_P_OUT")!.BitIdx.Should().Be(0);
            plan.Find("SO_HB_RES5_N_OUT")!.BitIdx.Should().Be(1);
            plan.TotalBytes.Should().Be(2);
        }

        [Fact]
        public void Plan_Sa5290xDutyByte_AlignsAfterDirectionBits()
        {
            // 方向位占 2 bit 后，占空比字节强对齐；前面不足一字节的位被丢弃
            var members = new List<EnumMemberModel>
            {
                Digital("SO_DI_CH1", 0),
                Pwm("SO_HB_RES5_P_OUT", 1),
                Pwm("SO_HB_RES5_N_OUT", 2),
            };
            var configs = new Dictionary<string, DoutConfigModel>
            {
                ["SO_HB_RES5_P_OUT"] = HBridgeConfig("SA5290x_SEL_5", 7, "SA5290x_INTPWM_OUT"),
                ["SO_HB_RES5_N_OUT"] = HBridgeConfig("SA5290x_SEL_5", 8, "SA5290x_INTPWM_OUT"),
            };

            var plan = OutputLayoutPlanner.Plan(members, configs, CanBytesPerFrame);

            plan.Find("SO_DI_CH1")!.ByteIdx.Should().Be(0);
            plan.Find("SO_HB_RES5_P_OUT")!.ByteIdx.Should().Be(0);
            plan.Find("SO_HB_RES5_P_OUT")!.BitIdx.Should().Be(1);
            plan.HBridgeGroups[0].DutyByteIdx.Should().Be(1);
            plan.TotalBytes.Should().Be(2);
        }

        [Fact]
        public void Plan_HBridgeChipPins1To4_FormsTwoHBridgeGroups()
        {
            var members = new List<EnumMemberModel>
            {
                Pwm("SO_HB1", 0),
                Pwm("SO_HB2", 1),
                Pwm("SO_HB3", 2),
                Pwm("SO_HB4", 3),
            };
            var configs = new Dictionary<string, DoutConfigModel>
            {
                ["SO_HB1"] = HBridgeConfig("DR780X_SEL_1", 1),
                ["SO_HB2"] = HBridgeConfig("DR780X_SEL_1", 2),
                ["SO_HB3"] = HBridgeConfig("DR780X_SEL_1", 3),
                ["SO_HB4"] = HBridgeConfig("DR780X_SEL_1", 4),
            };

            var plan = OutputLayoutPlanner.Plan(members, configs, CanBytesPerFrame);

            plan.HBridgeGroups.Should().HaveCount(2);
            plan.HBridgeGroups[0].MemberNames.Should().Equal("SO_HB1", "SO_HB2");
            plan.HBridgeGroups[1].MemberNames.Should().Equal("SO_HB3", "SO_HB4");
            plan.TotalBytes.Should().Be(1, "两组共 4 bit，恰好占满 1 字节");
        }

        [Fact]
        public void Plan_HBridgeChipPinsNotAdjacentPair_NoHBridgeGroup()
        {
            // 通道号 1 与 3 不构成相邻奇偶对（缺 2），两者均退回 PWM 通道分支
            var members = new List<EnumMemberModel>
            {
                Pwm("SO_HB_A", 0),
                Pwm("SO_HB_C", 1),
            };
            var configs = new Dictionary<string, DoutConfigModel>
            {
                ["SO_HB_A"] = HBridgeConfig("DR780X_SEL_1", 1),
                ["SO_HB_C"] = HBridgeConfig("DR780X_SEL_1", 3),
            };

            var plan = OutputLayoutPlanner.Plan(members, configs, CanBytesPerFrame);

            plan.HBridgeGroups.Should().BeEmpty();
            plan.Entries.Should().OnlyContain(e => e.Form == OutputLayoutForm.PwmChannel);
            plan.TotalBytes.Should().Be(2);
        }

        [Fact]
        public void Plan_HBridgeChipWithoutPinIndex_NoHBridgeGroup()
        {
            // pinIndex 无法提取通道号 → 不参与 H 桥配对
            var members = new List<EnumMemberModel>
            {
                Pwm("SO_HB_A", 0),
                Pwm("SO_HB_B", 1),
            };
            var configs = new Dictionary<string, DoutConfigModel>
            {
                ["SO_HB_A"] = HBridgeConfig("DR780X_SEL_1"),
                ["SO_HB_B"] = HBridgeConfig("DR780X_SEL_1"),
            };

            var plan = OutputLayoutPlanner.Plan(members, configs, CanBytesPerFrame);

            plan.HBridgeGroups.Should().BeEmpty();
            plan.Entries.Should().OnlyContain(e => e.Form == OutputLayoutForm.PwmChannel);
        }

        [Fact]
        public void Plan_HBridgeChipLeftoverOddPin_FallsBackToPwmChannel()
        {
            // 同芯片通道号 1、2、5：仅 (1,2) 成组，通道 5 无 6 配对 → 退回 PWM 通道分支
            var members = new List<EnumMemberModel>
            {
                Pwm("SO_HB_A", 0),
                Pwm("SO_HB_B", 1),
                Pwm("SO_HB_E", 2),
            };
            var configs = new Dictionary<string, DoutConfigModel>
            {
                ["SO_HB_A"] = HBridgeConfig("DR780X_SEL_1", 1),
                ["SO_HB_B"] = HBridgeConfig("DR780X_SEL_1", 2),
                ["SO_HB_E"] = HBridgeConfig("DR780X_SEL_1", 5),
            };

            var plan = OutputLayoutPlanner.Plan(members, configs, CanBytesPerFrame);

            plan.HBridgeGroups.Should().HaveCount(1);
            plan.Find("SO_HB_A")!.Form.Should().Be(OutputLayoutForm.HBridge);
            plan.Find("SO_HB_E")!.Form.Should().Be(OutputLayoutForm.PwmChannel);
            plan.TotalBytes.Should().Be(2);
        }

        [Fact]
        public void Plan_NonHBridgeOutputType_SameChipAdjacentPins_NoHBridgeGroup()
        {
            // 非 H 桥输出类型（如 SA521xxhhp_PWM_OUT）即使同芯片相邻通道号也不成组，退回 PWM 通道分支
            var members = new List<EnumMemberModel>
            {
                Pwm("SO_P_A", 0),
                Pwm("SO_P_B", 1),
            };
            var configs = new Dictionary<string, DoutConfigModel>
            {
                ["SO_P_A"] = new() { OutputType = "SA521xxhhp_PWM_OUT", GrpName = "SA52106HHP_PWM1", PortName = "SA52106HHP_SEL_5", PinIndex = "SA52106HHP_HB1" },
                ["SO_P_B"] = new() { OutputType = "SA521xxhhp_PWM_OUT", GrpName = "SA52106HHP_PWM4", PortName = "SA52106HHP_SEL_5", PinIndex = "SA52106HHP_HB2" },
            };

            var plan = OutputLayoutPlanner.Plan(members, configs, CanBytesPerFrame);

            plan.HBridgeGroups.Should().BeEmpty();
            plan.Entries.Should().OnlyContain(e => e.Form == OutputLayoutForm.PwmChannel);
        }

        [Fact]
        public void Plan_FindUnknownMember_ReturnsNull()
        {
            var plan = OutputLayoutPlanner.Plan(new List<EnumMemberModel>(), EmptyConfigs, CanBytesPerFrame);

            plan.Find("SO_NOT_EXIST").Should().BeNull();
        }

        [Fact]
        public void Plan_NullMembers_ThrowsArgumentNullException()
        {
            var act = () => OutputLayoutPlanner.Plan(null!, EmptyConfigs, CanBytesPerFrame);

            act.Should().Throw<ArgumentNullException>();
        }

        [Fact]
        public void Plan_NullConfigs_ThrowsArgumentNullException()
        {
            var act = () => OutputLayoutPlanner.Plan(new List<EnumMemberModel>(), null!, CanBytesPerFrame);

            act.Should().Throw<ArgumentNullException>();
        }

        [Fact]
        public void Plan_InvalidBytesPerFrame_ThrowsArgumentOutOfRangeException()
        {
            var act = () => OutputLayoutPlanner.Plan(new List<EnumMemberModel>(), EmptyConfigs, 0);

            act.Should().Throw<ArgumentOutOfRangeException>();
        }
    }
}