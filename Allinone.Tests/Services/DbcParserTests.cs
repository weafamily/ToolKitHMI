using System;
using System.IO;
using System.Linq;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Dbc;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// P0：DBC 解析与信号解码（Intel/Motorola、有符号、值表、多路复用、扩展帧）。
    /// </summary>
    public class DbcParserTests
    {
        private const string SampleDbc = """
            NS_ :
            BS_:
            BU_: ECU

            BO_ 256 Engine: 8 ECU
             SG_ Speed : 0|16@1+ (0.25,0) [0|16383.75] "km/h" ECU
             SG_ Gear : 16|4@1+ (1,0) [0|15] "" ECU
             SG_ Temp : 23|8@0- (1,-40) [-40|215] "degC" ECU

            VAL_ 256 Gear 0 "P" 1 "R" 2 "N" 3 "D" ;

            BO_ 2147483904 ExtFrame: 8 ECU
             SG_ Value : 0|8@1+ (1,0) [0|255] "" ECU

            BO_ 512 MuxFrame: 8 ECU
             SG_ Selector M : 0|8@1+ (1,0) [0|255] "" ECU
             SG_ ValueA m0 : 8|8@1+ (1,0) [0|255] "" ECU
             SG_ ValueB m1 : 8|8@1+ (1,0) [0|255] "" ECU
            """;

        [Fact]
        public void Parse_RecognizesStandardAndExtendedFrames()
        {
            var database = new DbcParser().Parse(SampleDbc, "sample.dbc");

            database.FrameCount.Should().Be(3);
            database.FindFrame(0x100, isExtended: false).Should().NotBeNull();
            database.FindFrame(0x100, isExtended: true).Should().NotBeNull();
            database.FindFrame(0x200, isExtended: false).Should().NotBeNull();
        }

        [Fact]
        public void Decode_IntelSignalAppliesFactorAndValueTable()
        {
            var database = new DbcParser().Parse(SampleDbc, "sample.dbc");
            var frame = database.FindFrame(0x100, isExtended: false)!;

            // Speed raw=800 (0x0320) → 200 km/h；Gear raw=3 → "D"
            var message = new CanMessage(0, 0, 0x100,
                new byte[] { 0x20, 0x03, 0x03, 0, 0, 0, 0, 0 },
                CanDirectionType.Rx);

            var signals = frame.Decode(message);

            signals.Should().Contain(s => s.SignalName == "Speed" && Math.Abs(s.PhysicalValue - 200) < 1e-9);
            signals.Should().Contain(s => s.SignalName == "Gear" && s.ValueText == "D");
            signals.Should().NotContain(s => s.SignalName == "Gear" && s.ValueText == null);
        }

        [Fact]
        public void Decode_MotorolaSignedSignalHandlesTwoComplementAndOffset()
        {
            var database = new DbcParser().Parse(SampleDbc, "sample.dbc");
            var frame = database.FindFrame(0x100, isExtended: false)!;

            // Temp 起始位 23（byte2 MSB），raw=0x10 → 16 - 40 = -24
            var positive = new CanMessage(0, 0, 0x100,
                new byte[] { 0, 0, 0x10, 0, 0, 0, 0, 0 },
                CanDirectionType.Rx);
            frame.Decode(positive).Should()
                .Contain(s => s.SignalName == "Temp" && Math.Abs(s.PhysicalValue - (-24)) < 1e-9);

            // raw=0xFF → 有符号 -1 → -41
            var negative = new CanMessage(0, 0, 0x100,
                new byte[] { 0, 0, 0xFF, 0, 0, 0, 0, 0 },
                CanDirectionType.Rx);
            frame.Decode(negative).Should()
                .Contain(s => s.SignalName == "Temp" && Math.Abs(s.PhysicalValue - (-41)) < 1e-9);
        }

        [Fact]
        public void Decode_MultiplexedFrameOnlyReturnsMatchingSignals()
        {
            var database = new DbcParser().Parse(SampleDbc, "sample.dbc");
            var frame = database.FindFrame(0x200, isExtended: false)!;

            // Selector=0 → ValueA=10；ValueB 不应出现
            var message = new CanMessage(0, 0, 0x200,
                new byte[] { 0x00, 0x0A, 0, 0, 0, 0, 0, 0 },
                CanDirectionType.Rx);

            var signals = frame.Decode(message);

            signals.Should().Contain(s => s.SignalName == "Selector" && Math.Abs(s.RawValue) < 1e-9);
            signals.Should().Contain(s => s.SignalName == "ValueA" && Math.Abs(s.RawValue - 10) < 1e-9);
            signals.Should().NotContain(s => s.SignalName == "ValueB");
        }

        [Fact]
        public void Decode_SkipsSignalsWhenDataTooShort()
        {
            var database = new DbcParser().Parse(SampleDbc, "sample.dbc");
            var frame = database.FindFrame(0x100, isExtended: false)!;

            var message = new CanMessage(0, 0, 0x100, new byte[] { 0x20, 0x03 }, CanDirectionType.Rx);

            frame.Decode(message).Should().OnlyContain(s => s.SignalName == "Speed");
        }

        // ── PR12b：CM_ / BA_ / SG_MUL_VAL_ ───────────────────────────────────

        private const string MetadataDbc = """
            CM_ "Network level comment";
            BA_ "BusType" "CAN FD";
            BA_ "GenMsgCycleTime" BO_ 512 20;
            BA_ "Unit" SG_ 512 ValueA "km/h";

            BO_ 512 MuxFrame: 8 ECU
             SG_ Selector M : 0|8@1+ (1,0) [0|255] "" ECU
             SG_ ValueA m0 : 8|8@1+ (1,0) [0|255] "" ECU
             SG_ ValueB m1 : 16|8@1+ (1,0) [0|255] "" ECU
             SG_ Wide : 24|8@1+ (1,0) [0|255] "" ECU

            CM_ BO_ 512 "Multiplexed frame";
            CM_ SG_ 512 ValueA "Value A comment";
            SG_MUL_VAL_ 512 ValueB Selector 1-3, 7;
            SG_MUL_VAL_ 512 Wide Selector 0-5;
            """;

        [Fact]
        public void Parse_ReadsCommentsAttributesAndMultiplexerRanges()
        {
            var database = new DbcParser().Parse(MetadataDbc, "meta.dbc");

            database.Description.Should().Be("Network level comment");
            database.Attributes["BusType"].Should().Be("CAN FD");

            var frame = database.FindFrame(0x200, isExtended: false)!;
            frame.Comment.Should().Be("Multiplexed frame");
            frame.Attributes["GenMsgCycleTime"].Should().Be("20");

            var valueA = frame.Signals.Single(s => s.Name == "ValueA");
            valueA.Comment.Should().Be("Value A comment");
            valueA.Attributes["Unit"].Should().Be("km/h");

            var valueB = frame.Signals.Single(s => s.Name == "ValueB");
            valueB.MultiplexerSignalName.Should().Be("Selector");
            valueB.MultiplexerRanges.Should().Equal(
                new DbcValueRange(1, 3), new DbcValueRange(7, 7));
        }

        [Fact]
        public void Decode_RespectsExtendedMultiplexingRanges()
        {
            var database = new DbcParser().Parse(MetadataDbc, "meta.dbc");
            var frame = database.FindFrame(0x200, isExtended: false)!;

            // Selector=2：ValueB 因 SG_MUL_VAL_(1-3) 有效（其 m1 单值本身不匹配）
            var atTwo = frame.Decode(new CanMessage(0, 0, 0x200,
                new byte[] { 2, 0x0A, 0x0B, 0x0C, 0, 0, 0, 0 }, CanDirectionType.Rx));
            atTwo.Should().Contain(s => s.SignalName == "ValueB" && Math.Abs(s.RawValue - 0x0B) < 1e-9);
            atTwo.Should().Contain(s => s.SignalName == "Wide");
            atTwo.Should().NotContain(s => s.SignalName == "ValueA", "ValueA 的 m0 不匹配且无扩展范围");

            // Selector=5：ValueB 不在范围内；Wide(0-5) 仍有效
            var atFive = frame.Decode(new CanMessage(0, 0, 0x200,
                new byte[] { 5, 0, 0x0B, 0x0C, 0, 0, 0, 0 }, CanDirectionType.Rx));
            atFive.Should().NotContain(s => s.SignalName == "ValueB");
            atFive.Should().Contain(s => s.SignalName == "Wide");

            // Selector=7：ValueB 有效；Wide(0-5) 失效
            var atSeven = frame.Decode(new CanMessage(0, 0, 0x200,
                new byte[] { 7, 0, 0x0B, 0x0C, 0, 0, 0, 0 }, CanDirectionType.Rx));
            atSeven.Should().Contain(s => s.SignalName == "ValueB");
            atSeven.Should().NotContain(s => s.SignalName == "Wide");

            // Selector=8：两者都不在范围内
            var atEight = frame.Decode(new CanMessage(0, 0, 0x200,
                new byte[] { 8, 0, 0x0B, 0x0C, 0, 0, 0, 0 }, CanDirectionType.Rx));
            atEight.Should().NotContain(s => s.SignalName == "ValueB");
            atEight.Should().NotContain(s => s.SignalName == "Wide");
        }

        [Fact]
        public void Parse_ThrowsWhenNoFrames()
        {
            var act = () => new DbcParser().Parse("NS_ :\nBS_:\n", "empty.dbc");

            act.Should().Throw<DbcFormatException>();
        }

        /// <summary>
        /// 回归：NS_ 符号清单里的裸 CM_/VAL_ 只是名称，不能被当作多行语句起点；
        /// 否则会把后续 BO_/SG_ 定义整段合并吞掉，误报“未找到任何 BO_ 帧定义”。
        /// </summary>
        [Fact]
        public void Parse_NameSectionWithBareCmToken_DoesNotSwallowFrames()
        {
            const string dbc = """
                VERSION "V5.1.2"

                NS_ :
                	NS_DESC_
                	CM_
                	BA_DEF_
                	BA_
                	VAL_
                	SG_MUL_VAL_

                BS_:

                BU_: VDC VIU_R

                BO_ 277 BMS_0x115: 24 VDC
                 SG_ BMS_Chks2_0x115 : 135|8@0+ (1,0) [0|255] "" VIU_R

                BO_ 849 BMS_0x351: 48 VDC
                 SG_ BMS_PwrBattTRFlt : 141|1@0+ (1,0) [0|1] "" VIU_R

                CM_ "Revision:V2.1;";
                """;

            var database = new DbcParser().Parse(dbc, "baic.dbc");

            database.FrameCount.Should().Be(2);
            database.FindFrame(277, isExtended: false).Should().NotBeNull();
            database.FindFrame(849, isExtended: false).Should().NotBeNull();
        }

        /// <summary>兼容未写 BS_: 的 DBC：NS_ 清单后直接出现帧定义时也能正确结束清单。</summary>
        [Fact]
        public void Parse_NameSectionWithoutBs_StillParsesFrames()
        {
            const string dbc = """
                NS_ :
                	CM_
                	VAL_

                BU_: ECU

                BO_ 256 Engine: 8 ECU
                 SG_ Speed : 0|8@1+ (1,0) [0|255] "" ECU
                """;

            new DbcParser().Parse(dbc, "no-bs.dbc").FrameCount.Should().Be(1);
        }

        /// <summary>异常文件防护：未闭合的 CM_ 不能把后续 BO_/SG_ 定义吞进同一条逻辑行。</summary>
        [Fact]
        public void Parse_UnterminatedComment_DoesNotSwallowFollowingFrames()
        {
            const string dbc = """
                NS_ :
                BS_:

                CM_ "unterminated comment without terminator
                BO_ 256 Engine: 8 ECU
                 SG_ Speed : 0|8@1+ (1,0) [0|255] "" ECU
                """;

            new DbcParser().Parse(dbc, "broken-comment.dbc").FrameCount.Should().Be(1);
        }

        /// <summary>
        /// 事故文件端到端回归：BAIC VDC 矩阵 DBC 含 47 个帧定义。
        /// 资源缺失时直接返回（不同工作副本可能未携带 TestResources）。
        /// </summary>
        [Fact]
        public void Parse_BaicVdcMatrixFromTestResources_LoadsAllFrames()
        {
            string? repoRoot = FindRepositoryRoot();
            if (repoRoot == null)
                return;

            string path = Path.Combine(repoRoot, "TestResources",
                "BAIC_B70KS(EP2)_VDC BUS_Matrix_CANFD_V5.1.2_20261018_VIU_R.dbc");
            if (!File.Exists(path))
                return;

            var database = new DbcParser().Parse(DbcParser.ReadFileText(path), Path.GetFileName(path));

            database.FrameCount.Should().Be(47);
            database.FindFrame(0x115, isExtended: false).Should().NotBeNull();
            database.FindFrame(0x351, isExtended: false).Should().NotBeNull();
        }

        /// <summary>从测试输出目录向上查找含 Allinone.sln 的仓库根目录。</summary>
        private static string? FindRepositoryRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "Allinone.sln")))
                    return dir.FullName;
                dir = dir.Parent;
            }
            return null;
        }
    }
}
