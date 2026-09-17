using System.Collections.Generic;
using FluentAssertions;
using Allinone.Models;
using Allinone.Services.HwaIoGen;
using Xunit;
using Allinone.Models.Hwa;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// HeaderParser 枚举解析测试（P1-10）。
    /// 验证：负显式值（= -1）回退为自动计数——解析层保证 GlobalIndex ≥ 0 不变量
    /// （负值会导致生成端 arr[-1] / 1 &lt;&lt; -1 非法 C 代码）。
    /// </summary>
    public class HeaderParserTests
    {
        private static List<EnumMemberModel> Parse(string source, string targetEnum = "INPUTS_ENUM")
        {
            var parser = new HeaderParser();
            return parser.ParseEnums(source, targetEnum, MemberCategory.Input, startIndex: 0);
        }

        [Fact]
        public void ParseEnums_NegativeExplicitValue_FallsBackToAutoCounter_KeepsIndexNonNegative()
        {
            var source = @"typedef enum {
                MEM_A = 0,
                MEM_B = 1,
                MEM_INVALID = -1,
                MEM_C
            } INPUTS_ENUM;";

            var result = Parse(source);

            result.Should().HaveCount(4);
            // 负值成员回退为自动计数（连续递增），不产生负 GlobalIndex
            result[0].GlobalIndex.Should().Be(0);
            result[1].GlobalIndex.Should().Be(1);
            result[2].MemberName.Should().Be("MEM_INVALID");
            result[2].GlobalIndex.Should().Be(2, "负显式值必须回退为自动计数（GlobalIndex ≥ 0 不变量）");
            // 回退后计数器继续连续——位打包语义不破坏
            result[3].MemberName.Should().Be("MEM_C");
            result[3].GlobalIndex.Should().Be(3);
        }

        [Fact]
        public void ParseEnums_NegativeValue_DoesNotAffectLaterPositiveExplicitValues()
        {
            var source = @"typedef enum {
                MEM_A = -1,
                MEM_B = 5,
                MEM_C = 0x10
            } INPUTS_ENUM;";

            var result = Parse(source);

            result[0].GlobalIndex.Should().Be(0, "负值成员回退为自动计数");
            result[1].GlobalIndex.Should().Be(5, "后续正显式值不受影响");
            result[2].GlobalIndex.Should().Be(0x10, "后续十六进制显式值不受影响");
        }

        [Fact]
        public void ParseEnums_PositiveValues_Regression()
        {
            var source = @"typedef enum {
                MEM_A = 0,
                MEM_B = 3,
                MEM_C
            } INPUTS_ENUM;";

            var result = Parse(source);

            result[0].GlobalIndex.Should().Be(0);
            result[1].GlobalIndex.Should().Be(3);
            result[2].GlobalIndex.Should().Be(4, "显式值跳转后计数器继续递增");
        }

        // ═══════════════════════════════════════════════════════════
        //  P2-17：符号引用 + 超长 offset 不中断解析
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void ParseEnums_ExpressionWithHugeOffset_DoesNotThrow_ContinuesParsing()
        {
            // 符号引用 + 远超 int 范围的 offset：原 int.Parse 抛 OverflowException 中断整个解析；
            // P2-17：TryParse 失败 → 该成员回退自动计数，解析继续
            var source = @"typedef enum {
                MEM_BASE = 10,
                MEM_OVERFLOW = MEM_BASE + 999999999999999999999,
                MEM_AFTER
            } INPUTS_ENUM;";

            var result = Parse(source);

            result.Should().HaveCount(3);
            result[0].GlobalIndex.Should().Be(10);
            result[1].MemberName.Should().Be("MEM_OVERFLOW");
            result[1].GlobalIndex.Should().Be(11, "溢出表达式回退为自动计数（不抛异常）");
            result[2].MemberName.Should().Be("MEM_AFTER");
            result[2].GlobalIndex.Should().Be(12, "后续成员继续解析（不中断）");
        }

        // ═══════════════════════════════════════════════════════════
        //  X-Macro（宏展开枚举）：SLAVE1/2_DIGITAL_INPUT_TABLE 宏 token
        // ═══════════════════════════════════════════════════════════

        /// <summary>构造一份 hwa_YTM32Config1.h 形状的宏上下文（函数宏 DI1_DEFINE + 对象宏 TABLE）。</summary>
        private static HeaderMacroTable BuildConfigMacroTable()
        {
            var config = @"#define DI1_DEFINE(u8_signalName, u8_signalType, u8_mux, u8_channel) u8_signalName
#define SLAVE1_DIGITAL_INPUT_TABLE \
        DI1_DEFINE(SI_S1_F_WIPER_LOW_SPEED_OUT_DIAG_IN, AINTYPE_MUX_DG, DG_MUX_A_1, MUX_CH0),\
        DI1_DEFINE(SI_S1_HORN_CONTROL_OUT_DIAG_IN, AINTYPE_MUX_DG, DG_MUX_A_1, MUX_CH1)";
            var table = new HeaderMacroTable();
            table.Capture(config);
            return table;
        }

        [Fact]
        public void ParseEnums_XMacroTableExpandsMembers_NoPhantomToken_IndexesContinuous()
        {
            // INPUTS_ENUM 中嵌入了 SLAVE1_DIGITAL_INPUT_TABLE 宏 token；
            // 传入宏上下文后，应展开为真实成员（无 SLAVE1_DIGITAL_INPUT_TABLE 伪成员）且索引连续。
            var source = @"typedef enum {
                SI_BRAKE_PEDAL_SIG1_IN,
                SLAVE1_DIGITAL_INPUT_TABLE,
                SI_IGN_FB_IN
            } INPUTS_ENUM;";

            var table = BuildConfigMacroTable();
            var parser = new HeaderParser();
            var result = parser.ParseEnums(source, "INPUTS_ENUM", MemberCategory.Input, startIndex: 0, table);

            // SI_BRAKE + 展开后的2个Slave信号 + SI_IGN_FB
            result.Should().HaveCount(4);
            // 宏 token 不应作为伪成员出现
            result.Should().NotContain(m => m.MemberName.Contains("DIGITAL_INPUT_TABLE"));
            result[0].MemberName.Should().Be("SI_BRAKE_PEDAL_SIG1_IN");
            result[1].MemberName.Should().Be("SI_S1_F_WIPER_LOW_SPEED_OUT_DIAG_IN");
            result[2].MemberName.Should().Be("SI_S1_HORN_CONTROL_OUT_DIAG_IN");
            result[3].MemberName.Should().Be("SI_IGN_FB_IN");
            // GlobalIndex 连续递增（无错位）
            for (int i = 0; i < result.Count; i++)
                result[i].GlobalIndex.Should().Be(i, "宏展开成员索引应连续，不对后续位打包造成错位");
        }

        [Fact]
        public void ParseEnums_WithoutMacroContext_PhantomTokenRemainsAsFalseMember()
        {
            // 不加宏上下文时（旧行为）SLAVE1_DIGITAL_INPUT_TABLE 会被当作一个字面伪成员解析，
            // 造成索引错位——回归基线用于说明修复的必要性。
            var source = @"typedef enum {
                SI_A,
                SLAVE1_DIGITAL_INPUT_TABLE,
                SI_B
            } INPUTS_ENUM;";

            var parser = new HeaderParser();
            var result = parser.ParseEnums(source, "INPUTS_ENUM", MemberCategory.Input, startIndex: 0);

            result.Should().HaveCount(3);
            result[1].MemberName.Should().Be("SLAVE1_DIGITAL_INPUT_TABLE", "无宏上下文时宏 token 退化为伪成员（旧行为基线）");
        }
    }
}
