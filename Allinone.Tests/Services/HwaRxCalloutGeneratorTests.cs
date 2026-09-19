using System.Collections.Generic;
using System.Text.RegularExpressions;
using Allinone.Models.Hwa;
using Allinone.Services.HwaIoGen;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// HwaRxCalloutGenerator 测试。
    /// 帧数取 <see cref="OutputLayoutPlanner"/> 的真实占用字节数，与全局缓冲声明、
    /// HWA_vTestOutput 生成器保持同一口径。
    /// </summary>
    public class HwaRxCalloutGeneratorTests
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

        private static GenerationContext BuildContext(List<EnumMemberModel> members) => new()
        {
            AllMembers = members,
            Bus = new CanStrategy(),
        };

        [Fact]
        public void Generate_FewOutputs_EmitsSingleFrameBranch()
        {
            var ctx = BuildContext(new List<EnumMemberModel> { Digital("SO_D0", 0) });

            var code = new HwaRxCalloutGenerator().Generate(ctx);

            Regex.Matches(code, "memcpy\\(").Count.Should().Be(1);
            code.Should().Contain("memcpy(g_u8_hwa_test_msg0, PduInfoPtr, DataLength);");
        }

        [Fact]
        public void Generate_InterleavedLayout_EmitsFrameBranchesByRealOccupancy()
        {
            // 数字量与 PWM 各 6 个交替：真实占用 12 字节 → 2 帧（旧估算式仅 1 帧）
            var members = new List<EnumMemberModel>();
            for (int i = 0; i < 6; i++)
            {
                members.Add(Digital($"SO_D{i}", i * 2));
                members.Add(Pwm($"SO_P{i}", i * 2 + 1));
            }

            var code = new HwaRxCalloutGenerator().Generate(BuildContext(members));

            Regex.Matches(code, "memcpy\\(").Count.Should().Be(2);
            code.Should().Contain("memcpy(g_u8_hwa_test_msg1, PduInfoPtr, DataLength);");
        }

        [Fact]
        public void Generate_NoOutputMembers_StillEmitsSingleFrameBranch()
        {
            var code = new HwaRxCalloutGenerator().Generate(BuildContext(new List<EnumMemberModel>()));

            Regex.Matches(code, @"if\(\(CanRxPduId == ").Count.Should().Be(1);
        }
    }
}