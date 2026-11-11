using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Allinone.Models.Hwa;
using Allinone.Services.HwaIoGen;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// HwaTestOutputGenerator 测试。
    /// 验证三分支（数字量 / PWM 通道 / H 桥）的生成形态，以及生成文本中的
    /// 帧号与帧内偏移与 <see cref="OutputLayoutPlanner"/> 规划结果逐条一致（防口径再次分叉）。
    /// </summary>
    public class HwaTestOutputGeneratorTests
    {
        private static EnumMemberModel Digital(string name, int globalIndex) => new()
        {
            MemberName = name,
            Category = MemberCategory.Output,
            GlobalIndex = globalIndex,
            IsPwm = false,
        };

        private static EnumMemberModel Pwm(string name, int globalIndex) => new()
        {
            MemberName = name,
            Category = MemberCategory.Output,
            GlobalIndex = globalIndex,
            IsPwm = true,
        };

        private static GenerationContext BuildContext(
            List<EnumMemberModel> members,
            Dictionary<string, DoutConfigModel>? configs = null) => new()
        {
            AllMembers = members,
            DoutConfigByName = configs ?? new Dictionary<string, DoutConfigModel>(),
            Bus = new CanStrategy(),
        };

        [Fact]
        public void Generate_DigitalOutput_UsesBitPackedMaskForm()
        {
            var ctx = BuildContext(new List<EnumMemberModel> { Digital("SO_D0", 0), Digital("SO_D1", 1) });

            var code = new HwaTestOutputGenerator().Generate(ctx);

            code.Should().Contain("void HWA_vTestOutput(void)");
            code.Should().Contain("HWA_SetOutput(SO_D0, (g_u8_hwa_test_msg0[0]&0x01)>>0);");
            code.Should().Contain("HWA_SetOutput(SO_D1, (g_u8_hwa_test_msg0[0]&0x02)>>1);");
        }

        [Fact]
        public void Generate_PwmChannel_TransmitsWholeByteValue()
        {
            var ctx = BuildContext(new List<EnumMemberModel> { Digital("SO_D0", 0), Pwm("SO_P0", 1) });

            var code = new HwaTestOutputGenerator().Generate(ctx);

            // PWM 通道强对齐到字节边界，独占整字节传值
            code.Should().Contain("/* PWM channel output */");
            code.Should().Contain("HWA_SetOutput(SO_P0, g_u8_hwa_test_msg0[1]);");
        }

        [Fact]
        public void Generate_HBridgeGroup_EmitsThreeStateBlockOnce()
        {
            var members = new List<EnumMemberModel> { Pwm("SO_HB_A", 0), Pwm("SO_HB_B", 1) };
            var configs = new Dictionary<string, DoutConfigModel>
            {
                ["SO_HB_A"] = new() { OutputType = "DRV780X_PWM_OUT", PortName = "DR780X_SEL_1", PinIndex = "DR780X_CHANNEL_1" },
                ["SO_HB_B"] = new() { OutputType = "DRV780X_PWM_OUT", PortName = "DR780X_SEL_1", PinIndex = "DR780X_CHANNEL_2" },
            };

            var code = new HwaTestOutputGenerator().Generate(BuildContext(members, configs));

            code.Should().Contain("/* PWM H-bridge group */");
            code.Should().Contain("if((g_u8_hwa_test_msg0[0]&0x01)>>0)");
            code.Should().Contain("else if((g_u8_hwa_test_msg0[0]&0x02)>>1)");
            code.Should().Contain("HWA_SetOutput(SO_HB_A, TLE9210X_LOW);");
            code.Should().Contain("HWA_SetOutput(SO_HB_B, TLE9210X_HIGH);");
            code.Should().Contain("HWA_SetOutput(SO_HB_A, TLE9210X_HIGHZ);");
            // 组块只渲染一次，不因两个成员各渲染一遍
            Regex.Matches(code, "PWM H-bridge group").Count.Should().Be(1);
        }

        [Fact]
        public void Generate_Sa5290xHBridge_UsesSharedDutyTemplate()
        {
            // SA5290x 内部 PWM：方向 2 bit + 正/反转共用 1 字节占空比，独立于通用 H 桥模板
            var members = new List<EnumMemberModel> { Pwm("SO_HB_A", 0), Pwm("SO_HB_B", 1) };
            var configs = new Dictionary<string, DoutConfigModel>
            {
                ["SO_HB_A"] = new() { OutputType = "SA5290x_INTPWM_OUT", PortName = "SA5290x_SEL_5", PinIndex = "SA5290x_CHANNEL7" },
                ["SO_HB_B"] = new() { OutputType = "SA5290x_INTPWM_OUT", PortName = "SA5290x_SEL_5", PinIndex = "SA5290x_CHANNEL8" },
            };

            var code = new HwaTestOutputGenerator().Generate(BuildContext(members, configs));

            code.Should().Contain("/* SA5290x internal-PWM H-bridge group (shared duty) */");
            code.Should().Contain("if((g_u8_hwa_test_msg0[0]&0x01)>>0)");
            code.Should().Contain("else if((g_u8_hwa_test_msg0[0]&0x02)>>1)");
            // bit0：P 侧拉低、N 侧给共用占空比
            code.Should().MatchRegex(@"if\(\(g_u8_hwa_test_msg0\[0\]&0x01\)>>0\)\s*\{\s*HWA_SetOutput\(SO_HB_A, TLE9210X_LOW\);\s*HWA_SetOutput\(SO_HB_B, g_u8_hwa_test_msg0\[1\]\);");
            // bit1：N 侧拉低、P 侧给同一占空比字节
            code.Should().MatchRegex(@"else if\(\(g_u8_hwa_test_msg0\[0\]&0x02\)>>1\)\s*\{\s*HWA_SetOutput\(SO_HB_B, TLE9210X_LOW\);\s*HWA_SetOutput\(SO_HB_A, g_u8_hwa_test_msg0\[1\]\);");
            code.Should().Contain("HWA_SetOutput(SO_HB_A, TLE9210X_HIGHZ);");
            code.Should().NotContain("TLE9210X_HIGH);");
            Regex.Matches(code, "SA5290x internal-PWM H-bridge group").Count.Should().Be(1);
        }

        [Fact]
        public void Generate_UnselectedMember_LineIsCommentedOutButKeepsSlot()
        {
            var members = new List<EnumMemberModel> { Digital("SO_D0", 0), Digital("SO_D1", 1) };
            members[0].IsSelected = false;

            var code = new HwaTestOutputGenerator().Generate(BuildContext(members));

            code.Should().Contain("//    HWA_SetOutput(SO_D0, (g_u8_hwa_test_msg0[0]&0x01)>>0);");
            code.Should().Contain("    HWA_SetOutput(SO_D1, (g_u8_hwa_test_msg0[0]&0x02)>>1);");
        }

        [Fact]
        public void Generate_InterleavedLayout_MatchesPlannedFrameAndByte()
        {
            // 数字量与 PWM 各 6 个交替：真实占用 12 字节 → 第 6 个 PWM 落在第 2 个数组
            var members = new List<EnumMemberModel>();
            for (int i = 0; i < 6; i++)
            {
                members.Add(Digital($"SO_D{i}", i * 2));
                members.Add(Pwm($"SO_P{i}", i * 2 + 1));
            }

            var ctx = BuildContext(members);
            var plan = OutputLayoutPlanner.Plan(members, ctx.DoutConfigByName, ctx.Bus.BytesPerFrame);
            var code = new HwaTestOutputGenerator().Generate(ctx);

            plan.TotalBytes.Should().Be(12);
            code.Should().Contain("HWA_SetOutput(SO_P5, g_u8_hwa_test_msg1[3]);");
        }

        [Fact]
        public void Generate_GeneratedAddresses_MatchPlannerEntries()
        {
            var members = new List<EnumMemberModel>
            {
                Digital("SO_D0", 0),
                Pwm("SO_P0", 1),
                Digital("SO_D1", 2),
                Pwm("SO_HB_A", 3),
                Pwm("SO_HB_B", 4),
            };
            var configs = new Dictionary<string, DoutConfigModel>
            {
                ["SO_HB_A"] = new() { OutputType = "DRV780X_PWM_OUT", PortName = "DR780X_SEL_1", PinIndex = "DR780X_CHANNEL_1" },
                ["SO_HB_B"] = new() { OutputType = "DRV780X_PWM_OUT", PortName = "DR780X_SEL_1", PinIndex = "DR780X_CHANNEL_2" },
            };

            var ctx = BuildContext(members, configs);
            var plan = OutputLayoutPlanner.Plan(members, ctx.DoutConfigByName, ctx.Bus.BytesPerFrame);
            var code = new HwaTestOutputGenerator().Generate(ctx);

            // 从生成文本反推 (成员 → 绝对字节)：数字量/ PWM 行同时覆盖两种形态
            var digital = Regex.Matches(code,
                @"HWA_SetOutput\((?<name>\w+), \(g_u8_hwa_test_msg(?<frame>\d+)\[(?<byte>\d+)\]&0x[0-9A-F]{2}\)>>(?<bit>\d+)\);");
            var pwm = Regex.Matches(code,
                @"HWA_SetOutput\((?<name>\w+), g_u8_hwa_test_msg(?<frame>\d+)\[(?<byte>\d+)\]\);");

            foreach (Match m in digital)
            {
                int absolute = int.Parse(m.Groups["frame"].Value) * ctx.Bus.BytesPerFrame
                    + int.Parse(m.Groups["byte"].Value);
                var entry = plan.Find(m.Groups["name"].Value)!;
                entry.ByteIdx.Should().Be(absolute);
                entry.BitIdx.Should().Be(int.Parse(m.Groups["bit"].Value));
            }

            foreach (Match m in pwm)
            {
                int absolute = int.Parse(m.Groups["frame"].Value) * ctx.Bus.BytesPerFrame
                    + int.Parse(m.Groups["byte"].Value);
                var entry = plan.Find(m.Groups["name"].Value)!;
                entry.ByteIdx.Should().Be(absolute);
                entry.BitIdx.Should().Be(0);
            }

            digital.Count.Should().Be(2);
            pwm.Count.Should().Be(1);
        }
    }
}