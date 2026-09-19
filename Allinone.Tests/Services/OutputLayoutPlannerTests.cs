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
    /// 验证 HWA_vTestOutput 的布局单点规划：数字量位打包 / PWM 通道整字节强对齐 / H 桥两两配对占 2 bit，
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

        /// <summary>构造 PWM 通道 Output 成员（不在 PWM 分组内，故走 PWM 通道分支）</summary>
        private static EnumMemberModel Pwm(string name, int globalIndex) => new()
        {
            MemberName = name,
            Category = MemberCategory.Output,
            GlobalIndex = globalIndex,
            IsPwm = true,
        };

        /// <summary>构造 PWM 分组配置（grpName 含 "PWM" → IsPwmGroup 为真）</summary>
        private static DoutConfigModel PwmGroupConfig(string grpName) => new()
        {
            OutputType = "PWM_OUT",
            GrpName = grpName,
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
                ["SO_HB_A"] = PwmGroupConfig("SA52106HHP_PWM1"),
                ["SO_HB_B"] = PwmGroupConfig("SA52106HHP_PWM1"),
            };

            var plan = OutputLayoutPlanner.Plan(members, configs, CanBytesPerFrame);

            plan.HBridgeGroups.Should().HaveCount(1);
            plan.HBridgeGroups[0].GrpName.Should().Be("SA52106HHP_PWM1");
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
                ["SO_HB_A"] = PwmGroupConfig("SA52106HHP_PWM2"),
                ["SO_HB_B"] = PwmGroupConfig("SA52106HHP_PWM2"),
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
        public void Plan_OddGroupMembers_LeftoverFallsBackToPwmChannel()
        {
            // 同组 3 个成员：仅前两个配对成 H 桥，余量退回 PWM 通道分支
            var members = new List<EnumMemberModel>
            {
                Pwm("SO_HB_A", 0),
                Pwm("SO_HB_B", 1),
                Pwm("SO_HB_C", 2),
            };
            var configs = new Dictionary<string, DoutConfigModel>
            {
                ["SO_HB_A"] = PwmGroupConfig("SA52106HHP_PWM3"),
                ["SO_HB_B"] = PwmGroupConfig("SA52106HHP_PWM3"),
                ["SO_HB_C"] = PwmGroupConfig("SA52106HHP_PWM3"),
            };

            var plan = OutputLayoutPlanner.Plan(members, configs, CanBytesPerFrame);

            plan.HBridgeGroups.Should().HaveCount(1);
            plan.Find("SO_HB_A")!.Form.Should().Be(OutputLayoutForm.HBridge);
            plan.Find("SO_HB_C")!.Form.Should().Be(OutputLayoutForm.PwmChannel);
            plan.TotalBytes.Should().Be(2);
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