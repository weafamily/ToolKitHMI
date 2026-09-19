using System.Collections.Generic;
using System.Text.RegularExpressions;
using Allinone.Models.Hwa;
using Allinone.Services.HwaIoGen;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// GlobalDeclarationsGenerator 测试。
    /// 重点验证 Output 缓冲数组个数取 <see cref="OutputLayoutPlanner"/> 的真实占用字节数，
    /// 修正「数字量与 PWM 通道交替」场景下的欠分配（生成代码引用未声明数组）。
    /// </summary>
    public class GlobalDeclarationsGeneratorTests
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
        public void Generate_PureDigitalOutput_DeclaresSingleArray()
        {
            var ctx = BuildContext(new List<EnumMemberModel> { Digital("SO_D0", 0), Digital("SO_D1", 1) });

            var code = new GlobalDeclarationsGenerator().Generate(ctx);

            Regex.Matches(code, @"UINT8 g_u8_hwa_test_msg\d+\[8\]").Count.Should().Be(1);
        }

        [Fact]
        public void Generate_InterleavedLayout_DeclaresArraysByRealOccupancy()
        {
            // 数字量与 PWM 各 6 个交替：旧估算式 7 字节 → 1 个数组；真实占用 12 字节 → 2 个数组
            var members = new List<EnumMemberModel>();
            for (int i = 0; i < 6; i++)
            {
                members.Add(Digital($"SO_D{i}", i * 2));
                members.Add(Pwm($"SO_P{i}", i * 2 + 1));
            }

            var code = new GlobalDeclarationsGenerator().Generate(BuildContext(members));

            code.Should().Contain("UINT8 g_u8_hwa_test_msg0[8] = {0};");
            code.Should().Contain("UINT8 g_u8_hwa_test_msg1[8] = {0};");
            Regex.Matches(code, @"UINT8 g_u8_hwa_test_msg\d+\[8\]").Count.Should().Be(2);
        }
    }
}