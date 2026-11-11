using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Allinone.Models;
using Allinone.Models.Hwa;

namespace Allinone.Services.HwaIoGen
{
    /// <summary>
    /// IO 源文件解析器实现 — 从 hwa_Io_test.c 解析 4 种信号映射模式：
    ///   1. InputMonitor    — s_au8_inputData{N}[byte] |= HWA_GetInput(ENUM) << bit;
    ///   2. OutputMonitor   — s_au8_outputData{N}[byte] |= HWA_GetOutputStatus(ENUM) << bit;
    ///                        （含三元归一化变体 ((HWA_GetOutputStatus(ENUM)>0)?1:0)，为已知 outputType 类型的通用形态，
    ///                          不代表 PWM；PWM 判定改由 HWA_vTestOutput 形态给出）
    ///   3. HWA_vTestOutput — HWA_SetOutput(ENUM, g_u8_hwa_test_msg{N}[byte]);  (PWM) / (g_u8_hwa_test_msg{N}[byte]&0xMASK)>>bit;  (DIG)
    ///                        / H 桥三态组（if / else if / else + TLE9210X_LOW/HIGH/HIGHZ，组内成员各占 1 bit，IsPwm=false）
    ///   4. AdcMonitor      — s_au8_AdcData{N}[byte] = HWA_GetAnalogMcuData(ENUM);  / HWA_GetAnalogMuxData(ENUM, MUX_CHx);
    ///
    /// CanId 来源：s_pduInfo.id = 0xXXX | CANIF_FD_FLAG;
    /// DataLength 来源：UINT8 arrName[N] = {0};
    /// TestFrame CanId 来源：CanRxPduId == (0x5F0 | CANIF_FD_FLAG)
    /// </summary>
    public sealed class IoSourceParser : IIoSourceParser
    {
        // ── 模式1：InputMonitor 位打包 ──
        //   s_au8_inputData0[0] |=  HWA_GetInput(SI_BRAKE_PEDAL_SIG1_IN) << 0;
        private static readonly Regex _inputBitPackRe = new(
            @"s_au8_inputData(?<frame>\d+)\[(?<byte>\d+)\]\s*\|=\s*HWA_GetInput\(\s*(?<enum>\w+)\s*\)\s*<<\s*(?<bit>\d+)",
            RegexOptions.Compiled);

        // ── 模式2a：OutputMonitor 位打包 - 普通格式 ──
        //   s_au8_outputData0[0] |=  HWA_GetOutputStatus(SO_LF_POS_LAMP_EN_OUT) << 0;
        private static readonly Regex _outputBitPackRe = new(
            @"s_au8_outputData(?<frame>\d+)\[(?<byte>\d+)\]\s*\|=\s*HWA_GetOutputStatus\(\s*(?<enum>\w+)\s*\)\s*<<\s*(?<bit>\d+)",
            RegexOptions.Compiled);

        // ── 模式2b：OutputMonitor 位打包 - 三元归一化包装 ──
        //   s_au8_outputData0[6] |=  ((HWA_GetOutputStatus(SO_LF_ROOF_LIGHT_PWM_OUT)>0)?1:0) << 2;
        //   注意：三元是「已知 outputType 类型」的通用 getter 形态，不代表 PWM
        private static readonly Regex _outputNormalizedBitPackRe = new(
            @"s_au8_outputData(?<frame>\d+)\[(?<byte>\d+)\]\s*\|=\s*\(\s*\(\s*HWA_GetOutputStatus\(\s*(?<enum>\w+)\s*\)\s*>\s*0\s*\)\s*\?\s*1\s*:\s*0\s*\)\s*<<\s*(?<bit>\d+)",
            RegexOptions.Compiled);

        // ── 模式2c：OutputMonitor 位打包 - H 桥 getter（>0 且 != TLE9210X_HIGHZ）──
        //   s_au8_outputData0[9] |=  ((HWA_GetOutputStatus(SO_HB_RES5_N_OUT)>0 && (HWA_GetOutputStatus(SO_HB_RES5_N_OUT)!=TLE9210X_HIGHZ))?1:0) << 3;
        //   与 2b 的 >0 三元形态互斥：HIGHZ 需判 0，故生成器对 H 桥成员改用该形态
        private static readonly Regex _outputHBridgeBitPackRe = new(
            @"s_au8_outputData(?<frame>\d+)\[(?<byte>\d+)\]\s*\|=\s*\(\s*\(\s*HWA_GetOutputStatus\(\s*(?<enum>\w+)\s*\)\s*>\s*0\s*&&\s*\(\s*HWA_GetOutputStatus\(\s*\k<enum>\s*\)\s*!=\s*TLE9210X_HIGHZ\s*\)\s*\)\s*\?\s*1\s*:\s*0\s*\)\s*<<\s*(?<bit>\d+)",
            RegexOptions.Compiled);

        // ── 模式3a：HWA_vTestOutput - PWM 输出（每通道1字节）──
        //   HWA_SetOutput(SO_LF_ROOF_LIGHT_PWM_OUT, g_u8_hwa_test_msg0[0]);
        private static readonly Regex _testOutputPwmRe = new(
            @"HWA_SetOutput\(\s*(?<enum>\w+)\s*,\s*g_u8_hwa_test_msg(?<frame>\d+)\[(?<byte>\d+)\]\s*\)",
            RegexOptions.Compiled);

        // ── 模式3b：HWA_vTestOutput - 数字输出（位解包）──
        //   HWA_SetOutput(SO_LF_POS_LAMP_EN_OUT, (g_u8_hwa_test_msg0[30]&0x01)>>0);
        private static readonly Regex _testOutputDigRe = new(
            @"HWA_SetOutput\(\s*(?<enum>\w+)\s*,\s*\(\s*g_u8_hwa_test_msg(?<frame>\d+)\[(?<byte>\d+)\]\s*&\s*0x(?<mask>[0-9A-Fa-f]+)\s*\)\s*>>\s*(?<bit>\d+)\s*\)",
            RegexOptions.Compiled);

        // ── 模式3c：HWA_vTestOutput - H 桥三态组（if / else if / else + TLE9210X_LOW/HIGH/HIGHZ）──
        //   if((g_u8_hwa_test_msg0[16]&0x01)>>0)
        //   {
        //       HWA_SetOutput(SO_LR_STIFFNESS_VALVE_OUT, TLE9210X_LOW);
        //       HWA_SetOutput(SO_RR_STIFFNESS_VALVE_OUT, TLE9210X_HIGH);
        //   }
        //   else if((g_u8_hwa_test_msg0[16]&0x02)>>1) { ... }
        //   else { ... TLE9210X_HIGHZ ... }
        //   位置推导：if 条件取 frame/byte/bit0，else if 条件取 bit1；
        //   if 分支体内 TLE9210X_LOW → bit0、TLE9210X_HIGH → bit1（与生成器 di 顺序一致）。
        //   组内成员在测试帧中各占 1 bit（与 DIG 同构），故 IsPwm=false。
        private static readonly Regex _testOutputHBridgeRe = new(
            @"if\s*\(\s*\(\s*g_u8_hwa_test_msg(?<frame>\d+)\[(?<byte>\d+)\]\s*&\s*0x[0-9A-Fa-f]+\s*\)\s*>>\s*(?<bit0>\d+)\s*\)" +
            @"\s*\{\s*(?<body0>[^}]*)\}" +
            @"\s*else\s+if\s*\(\s*\(\s*g_u8_hwa_test_msg\d+\[\d+\]\s*&\s*0x[0-9A-Fa-f]+\s*\)\s*>>\s*(?<bit1>\d+)\s*\)" +
            @"\s*\{\s*[^}]*\}" +
            @"\s*else\s*\{\s*[^}]*\}",
            RegexOptions.Compiled);

        // ── H 桥分支体内单条成员语句（提取成员名与电平）──
        private static readonly Regex _hBridgeMemberRe = new(
            @"HWA_SetOutput\(\s*(?<enum>\w+)\s*,\s*TLE9210X_(?<level>LOW|HIGH)\s*\)",
            RegexOptions.Compiled);

        // ── 模式3c-2：HWA_vTestOutput - SA5290x 内部 PWM H 桥（方向 2 bit + 共用占空比 1 字节）──
        //   if((g_u8_hwa_test_msg0[12]&0x08)>>3)            // bit0：驱动 N 侧
        //   {
        //       HWA_SetOutput(SO_HB_RES5_P_OUT, TLE9210X_LOW);
        //       HWA_SetOutput(SO_HB_RES5_N_OUT, g_u8_hwa_test_msg0[13]);
        //   }
        //   else if(...) { ... }                            // bit1：驱动 P 侧（N 拉低、P 给占空比）
        //   else { ... TLE9210X_HIGHZ ... }
        //   方向位归属：body0 中整字节传值（占空比）成员 → 方向 bit0，
        //   body0 中被拉低（TLE9210X_LOW）的成员 → 方向 bit1；
        //   两者共用同一占空比字节（TestDutyByteIdx）。
        private static readonly Regex _testOutputSa5290xRe = new(
            @"if\s*\(\s*\(\s*g_u8_hwa_test_msg(?<frame>\d+)\[(?<byte>\d+)\]\s*&\s*0x[0-9A-Fa-f]+\s*\)\s*>>\s*(?<bit0>\d+)\s*\)" +
            @"\s*\{\s*(?<body0>[^}]*)\}" +
            @"\s*else\s+if\s*\(\s*\(\s*g_u8_hwa_test_msg\d+\[\d+\]\s*&\s*0x[0-9A-Fa-f]+\s*\)\s*>>\s*(?<bit1>\d+)\s*\)" +
            @"\s*\{\s*(?<body1>[^}]*)\}" +
            @"\s*else\s*\{\s*[^}]*\}",
            RegexOptions.Compiled);

        // ── SA5290x H 桥分支体内单条成员语句（LOW/HIGHZ 或整字节占空比）──
        private static readonly Regex _hBridgeDutyMemberRe = new(
            @"HWA_SetOutput\(\s*(?<enum>\w+)\s*,\s*(?:TLE9210X_(?<level>LOW|HIGHZ)|g_u8_hwa_test_msg(?<dframe>\d+)\[(?<dbyte>\d+)\])",
            RegexOptions.Compiled);

        // ── 模式4a：AdcMonitor - MCU ADC ──
        //   s_au8_AdcData0[0] = HWA_GetAnalogMcuData(AIN_VBAT_B_EN);
        private static readonly Regex _adcMcuRe = new(
            @"s_au8_AdcData(?<frame>\d+)\[(?<byte>\d+)\]\s*=\s*HWA_GetAnalogMcuData\(\s*(?<enum>\w+)\s*\)",
            RegexOptions.Compiled);

        // ── 模式4b：AdcMonitor - MUX ADC ──
        //   s_au8_AdcData0[23] = HWA_GetAnalogMuxData(AN_MUX_1, MUX_CH0);
        private static readonly Regex _adcMuxRe = new(
            @"s_au8_AdcData(?<frame>\d+)\[(?<byte>\d+)\]\s*=\s*HWA_GetAnalogMuxData\(\s*(?<enum>\w+)\s*,\s*(?<ch>\w+)\s*\)",
            RegexOptions.Compiled);

        // ── 数组声明 - 提取 DataLength ──
        //   UINT8 s_au8_inputData0[64]={0};
        //   UINT8 g_u8_hwa_test_msg0[64] = {0};
        private static readonly Regex _arrayDeclRe = new(
            @"UINT8\s+(?<name>\w+)\s*\[\s*(?<size>\d+)\s*\]",
            RegexOptions.Compiled);

        // ── PDU sdu 锚点 ──
        //   s_pduInfo.sdu = s_au8_inputData0;
        private static readonly Regex _pduSduRe = new(
            @"s_pduInfo\.sdu\s*=\s*(?<arr>\w+)\s*;",
            RegexOptions.Compiled);

        // ── PDU id 表达式 ──
        //   s_pduInfo.id = 0x5FF | CANIF_FD_FLAG;
        private static readonly Regex _pduIdRe = new(
            @"s_pduInfo\.id\s*=\s*(?<expr>[^;]+);",
            RegexOptions.Compiled);

        // ── TestFrame CanId 提取（HWA_IO_Test_Message_Received_Callout 函数中）──
        //   CanRxPduId == (0x5F0 | CANIF_FD_FLAG)
        private static readonly Regex _testFrameIdRe = new(
            @"CanRxPduId\s*==\s*\(\s*0x(?<id>[0-9A-Fa-f]+)\s*\|\s*CANIF_FD_FLAG\s*\)",
            RegexOptions.Compiled);

        // ── TestFrame 数组关联 ──
        //   memcpy(g_u8_hwa_test_msg0, PduInfoPtr, DataLength);
        private static readonly Regex _testFrameArrRe = new(
            @"memcpy\s*\(\s*(?<arr>g_u8_hwa_test_msg\d+)\s*,",
            RegexOptions.Compiled);

        // ── 函数切分 ──
        //   void FuncName(void) { ... }
        private static readonly Regex _funcDeclRe = new(
            @"void\s+(?<name>\w+)\s*\(\s*void\s*\)\s*\{",
            RegexOptions.Compiled);

        // ── 十六进制字面量提取 ──
        private static readonly Regex _hexLiteralRe = new(@"0[xX]([0-9A-Fa-f]+)", RegexOptions.Compiled);

        // ──────────────────────────────────────────────────────────────── 公共方法

        /// <inheritdoc/>
        public ParsedIoResult Parse(string source, CancellationToken cancellationToken = default)
        {
            var result = new ParsedIoResult();
            if (string.IsNullOrEmpty(source)) return result;

            // 0. 过滤注释（行注释 //... 和块注释 /* ... */），避免注释中的代码被正则误匹配
            source = StripComments(source);

            try
            {
                return ParseCore(source, result, cancellationToken);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                // P0-10：最后防线——未知解析路径的异常转为告警，返回已解析部分（部分成功语义）
                result.Warnings.Add($"解析中断（未预期异常）: {ex.Message}");
                return result;
            }
        }

        /// <summary>
        /// 解析主流程（P0-10 拆分：主体容错由各阶段 TryParseField/SplitFunctions 承担，
        /// 本方法只被 <see cref="Parse"/> 的最后防线包裹）。
        /// </summary>
        private ParsedIoResult ParseCore(string source, ParsedIoResult result, CancellationToken cancellationToken)
        {
            // 1. 提取所有数组声明 → Dictionary<name, size>
            var arraySizes = ExtractArrayDeclarations(source, result);

            // 2. 提取 TestFrame CanId + 关联数组
            var testFrameMap = ExtractTestFrameMap(source, arraySizes, result);

            // 3. 全局 PDU 映射：arrName → (CanId, IsCanFd)
            //    扫描整个源文件的 s_pduInfo.sdu/id 配对，作为 BuildFrameCanIdMap 的兜底查找表。
            //    覆盖 sdu/id 配对在函数外（全局区/初始化函数）声明的非典型代码布局；
            //    函数内闭合场景仍由 body 重算兜底（见 BuildFrameCanIdMap）。
            var pduMap = ExtractPduMap(source, result);

            // 4. 按 C 函数体切分（P0-10：未闭合函数按文件尾截取并计数上报）
            var splitResult = SplitFunctions(source);
            if (splitResult.UnterminatedCount > 0)
                result.Warnings.Add($"函数切分: {splitResult.UnterminatedCount} 个函数未闭合，已按文件尾截取");

            // 5. 按函数名分发解析
            //    注：BuildFrameCanIdMap 优先查 pduMap 全局表，未命中时回退到函数 body 内重算，
            //    兼顾全局声明与函数内闭合两种代码布局。
            foreach (var fn in splitResult.Functions)
            {
                cancellationToken.ThrowIfCancellationRequested();

                switch (fn.Name)
                {
                    case "InputMonitor":
                        ParseInputMonitor(fn.Body, arraySizes, pduMap, result);
                        break;
                    case "OutputMonitor":
                        ParseOutputMonitor(fn.Body, arraySizes, pduMap, result);
                        break;
                    case "HWA_vTestOutput":
                        ParseHwaTestOutput(fn.Body, testFrameMap, result);
                        break;
                    case "AdcMonitor":
                        ParseAdcMonitor(fn.Body, arraySizes, pduMap, result);
                        break;
                }
            }

            // 6. 合并 OutputMonitor + HWA_vTestOutput → OutputSignals
            MergeOutputSignals(result);

            return result;
        }

        // ──────────────────────────────────────────────────────────────── 数组声明

        private static Dictionary<string, int> ExtractArrayDeclarations(string source, ParsedIoResult result)
        {
            var dict = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (Match m in _arrayDeclRe.Matches(source))
            {
                string name = m.Groups["name"].Value;
                // P0-10：超长数组大小（如 [4294967295]）→ 跳过该项并告警，不中断解析
                if (!TryParseField(m, "size", isHex: false, result, "数组声明", out int size))
                    continue;
                // 首次出现为准（避免函数内局部变量覆盖全局声明）
                if (!dict.ContainsKey(name))
                    dict[name] = size;
            }
            return dict;
        }

        // ──────────────────────────────────────────────────────────────── TestFrame 映射

        /// <summary>
        /// 提取 TestFrame (arrName → CanId, IsCanFd, DataLength) 映射。
        /// 从 HWA_IO_Test_Message_Received_Callout 函数中的 CanRxPduId == (0xXXX | CANIF_FD_FLAG)
        /// 和 memcpy(g_u8_hwa_test_msgN, ...) 关联。
        /// </summary>
        private static Dictionary<string, (int CanId, bool IsCanFd, int DataLength)> ExtractTestFrameMap(
            string source, Dictionary<string, int> arraySizes, ParsedIoResult result)
        {
            var dict = new Dictionary<string, (int, bool, int)>(StringComparer.Ordinal);

            var idMatches = _testFrameIdRe.Matches(source);
            var arrMatches = _testFrameArrRe.Matches(source);

            // 按 CanRxPduId 条件块顺序关联 memcpy 的数组
            // 每个 CanRxPduId 块内通常有一个 memcpy(g_u8_hwa_test_msgN, ...)
            int arrIdx = 0;
            foreach (Match idMatch in idMatches)
            {
                // P0-10：超长十六进制 CAN ID → 跳过该项并告警
                if (!TryParseField(idMatch, "id", isHex: true, result, "TestFrame CanId", out int canId))
                    continue;

                // 找该 id 块之后的第一个 memcpy 数组
                string arrName = string.Empty;
                for (int i = arrIdx; i < arrMatches.Count; i++)
                {
                    if (arrMatches[i].Index > idMatch.Index)
                    {
                        arrName = arrMatches[i].Groups["arr"].Value;
                        arrIdx = i + 1;
                        break;
                    }
                }
                if (string.IsNullOrEmpty(arrName)) continue;

                int dataLen = arraySizes.TryGetValue(arrName, out var sz) ? sz : 0;
                dict[arrName] = (canId, true, dataLen);  // CANIF_FD_FLAG 存在 → IsCanFd=true
            }
            return dict;
        }

        // ──────────────────────────────────────────────────────────────── 函数切分

        /// <summary>
        /// 函数切分结果（P0-10 修复）：已解析函数列表 + 未闭合函数计数。
        /// 未闭合函数按文件尾截取（不抛异常），数量由 Parse 记入告警——结构化上报。
        /// </summary>
        private readonly struct SplitFunctionsResult
        {
            public List<(string Name, string Body)> Functions { get; }
            public int UnterminatedCount { get; }

            public SplitFunctionsResult(List<(string Name, string Body)> functions, int unterminatedCount)
            {
                Functions = functions;
                UnterminatedCount = unterminatedCount;
            }
        }

        private static SplitFunctionsResult SplitFunctions(string source)
        {
            var list = new List<(string, string)>();
            int unterminatedCount = 0;
            var matches = _funcDeclRe.Matches(source);

            for (int i = 0; i < matches.Count; i++)
            {
                Match m = matches[i];
                string name = m.Groups["name"].Value;

                // 从函数声明后的 { 开始，用括号配对找到对应的 }
                int braceStart = m.Value.LastIndexOf('{');
                if (braceStart < 0) continue;
                int absBraceStart = m.Index + braceStart;

                int depth = 1;
                int pos = absBraceStart + 1;
                while (pos < source.Length && depth > 0)
                {
                    if (source[pos] == '{') depth++;
                    else if (source[pos] == '}') depth--;
                    pos++;
                }

                // P0-10 修复：未闭合函数（扫描到文件尾 depth 仍未归零）→ 按文件尾截取，
                // 不得出现负长度 Substring（原实现此处抛 ArgumentOutOfRangeException 毁掉整个解析）
                if (depth > 0)
                {
                    unterminatedCount++;
                    int end = source.Length;
                    int length = Math.Max(0, end - absBraceStart - 1);
                    list.Add((name, source.Substring(absBraceStart + 1, length)));
                    continue;
                }

                string body = source.Substring(absBraceStart + 1, pos - absBraceStart - 2);
                list.Add((name, body));
            }
            return new SplitFunctionsResult(list, unterminatedCount);
        }

        // ──────────────────────────────────────────────────────────────── 模式1：InputMonitor

        private static void ParseInputMonitor(string body, Dictionary<string, int> arraySizes,
            Dictionary<string, (int CanId, bool IsCanFd)> pduMap, ParsedIoResult result)
        {
            // 提取该函数内所有 sdu 锚点 → CanId 关联（优先查 pduMap 全局表，回退 body 重算）
            var frameCanIds = BuildFrameCanIdMap(body, "s_au8_inputData", pduMap, result);

            foreach (Match m in _inputBitPackRe.Matches(body))
            {
                // P0-10：字段非法/溢出 → 跳过该项并告警（统一容错策略）
                if (!TryParseField(m, "frame", isHex: false, result, "InputMonitor", out int frameIdx)) continue;
                if (!TryParseField(m, "byte", isHex: false, result, "InputMonitor", out int byteIdx)) continue;
                if (!TryParseField(m, "bit", isHex: false, result, "InputMonitor", out int bit)) continue;
                result.InputSignals.Add(new ParsedSignalInfo
                {
                    EnumId = m.Groups["enum"].Value,
                    FrameIndex = frameIdx,
                    ByteIdx = byteIdx,
                    BitOffset = bit,
                });
            }

            // 构建 FrameInfo
            string arrPrefix = "s_au8_inputData";
            foreach (var (arrName, canId, isFd) in frameCanIds)
            {
                int frameIdx = ExtractFrameIndex(arrName, arrPrefix);
                int dataLen = arraySizes.TryGetValue(arrName, out var sz) ? sz : 0;
                result.InputFrames.Add(new ParsedFrameInfo
                {
                    FrameIndex = frameIdx,
                    CanId = canId,
                    CanIdHex = $"0x{canId:X}",
                    IsCanFd = isFd,
                    DataLength = dataLen,
                    ArrayName = arrName,
                });
            }

            // 若未找到 PDU 关联，仍从数组声明构建 Frame（CanId=0 + Warning）
            if (result.InputFrames.Count == 0)
            {
                foreach (var arr in arraySizes.Keys)
                {
                    if (!arr.StartsWith(arrPrefix, StringComparison.Ordinal)) continue;
                    int frameIdx = ExtractFrameIndex(arr, arrPrefix);
                    result.InputFrames.Add(new ParsedFrameInfo
                    {
                        FrameIndex = frameIdx,
                        CanId = 0,
                        CanIdHex = "0x0",
                        IsCanFd = false,
                        DataLength = arraySizes[arr],
                        ArrayName = arr,
                    });
                    result.Warnings.Add($"InputMonitor: 数组 {arr} 未找到 s_pduInfo.id 关联，CanId=0");
                }
            }
        }

        // ──────────────────────────────────────────────────────────────── 模式2：OutputMonitor

        private static void ParseOutputMonitor(string body, Dictionary<string, int> arraySizes,
            Dictionary<string, (int CanId, bool IsCanFd)> pduMap, ParsedIoResult result)
        {
            var frameCanIds = BuildFrameCanIdMap(body, "s_au8_outputData", pduMap, result);

            // 临时列表：Monitor 位置（EnumId → (byte, bit)）
            // 注：Monitor 侧不产出 PWM 标记——三元归一化形态不再代表 PWM，
            // PWM 判定由 HWA_vTestOutput 的解包形态给出（见 ParseHwaTestOutput）
            var monitorMap = new Dictionary<string, (int Byte, int Bit)>(StringComparer.Ordinal);

            // 先匹配普通格式（未识别 outputType 的裸调用）
            foreach (Match m in _outputBitPackRe.Matches(body))
            {
                string enumId = m.Groups["enum"].Value;
                if (!TryParseField(m, "byte", isHex: false, result, "OutputMonitor", out int byteIdx)) continue;
                if (!TryParseField(m, "bit", isHex: false, result, "OutputMonitor", out int bit)) continue;
                monitorMap[enumId] = (byteIdx, bit);
            }

            // 再匹配三元归一化格式（已知 outputType 类型；与普通格式互斥，两者不会命中同一行）
            foreach (Match m in _outputNormalizedBitPackRe.Matches(body))
            {
                string enumId = m.Groups["enum"].Value;
                if (!TryParseField(m, "byte", isHex: false, result, "OutputMonitor(归一化)", out int byteIdx)) continue;
                if (!TryParseField(m, "bit", isHex: false, result, "OutputMonitor(归一化)", out int bit)) continue;
                monitorMap[enumId] = (byteIdx, bit);
            }

            // 再匹配 H 桥归一化格式（>0 且 != TLE9210X_HIGHZ；与 2b 互斥）
            foreach (Match m in _outputHBridgeBitPackRe.Matches(body))
            {
                string enumId = m.Groups["enum"].Value;
                if (!TryParseField(m, "byte", isHex: false, result, "OutputMonitor(H桥)", out int byteIdx)) continue;
                if (!TryParseField(m, "bit", isHex: false, result, "OutputMonitor(H桥)", out int bit)) continue;
                monitorMap[enumId] = (byteIdx, bit);
            }

            // 存储到临时字段（供 MergeOutputSignals 使用）
            // 直接构造 ParsedOutputSignal 的 Monitor 部分，Test 部分留空
            int frameIdx0 = 0;
            if (frameCanIds.Count > 0)
                frameIdx0 = ExtractFrameIndex(frameCanIds[0].ArrName, "s_au8_outputData");

            foreach (var kv in monitorMap)
            {
                result.OutputSignals.Add(new ParsedOutputSignal
                {
                    EnumId = kv.Key,
                    FrameIndex = frameIdx0,
                    // PWM 标记由 ParseHwaTestOutput 按 HWA_vTestOutput 形态回填
                    IsPwm = false,
                    MonitorByteIdx = kv.Value.Byte,
                    MonitorBitOffset = kv.Value.Bit,
                    // Test 部分由 MergeOutputSignals 填充
                    TestByteIdx = -1,
                    TestBitOffset = -1,
                });
            }

            // 构建 FrameInfo
            foreach (var (arrName, canId, isFd) in frameCanIds)
            {
                int frameIdx = ExtractFrameIndex(arrName, "s_au8_outputData");
                int dataLen = arraySizes.TryGetValue(arrName, out var sz) ? sz : 0;
                result.OutputMonitorFrames.Add(new ParsedFrameInfo
                {
                    FrameIndex = frameIdx,
                    CanId = canId,
                    CanIdHex = $"0x{canId:X}",
                    IsCanFd = isFd,
                    DataLength = dataLen,
                    ArrayName = arrName,
                });
            }

            if (result.OutputMonitorFrames.Count == 0)
            {
                foreach (var arr in arraySizes.Keys)
                {
                    if (!arr.StartsWith("s_au8_outputData", StringComparison.Ordinal)) continue;
                    int frameIdx = ExtractFrameIndex(arr, "s_au8_outputData");
                    result.OutputMonitorFrames.Add(new ParsedFrameInfo
                    {
                        FrameIndex = frameIdx,
                        CanId = 0,
                        CanIdHex = "0x0",
                        IsCanFd = false,
                        DataLength = arraySizes[arr],
                        ArrayName = arr,
                    });
                    result.Warnings.Add($"OutputMonitor: 数组 {arr} 未找到 s_pduInfo.id 关联，CanId=0");
                }
            }
        }

        // ──────────────────────────────────────────────────────────────── 模式3：HWA_vTestOutput

        private static void ParseHwaTestOutput(string body,
            Dictionary<string, (int CanId, bool IsCanFd, int DataLength)> testFrameMap,
            ParsedIoResult result)
        {
            // 临时列表：Test 位置（EnumId → (byte, bit, isPwm, frameIdx, dutyByte)）
            var testMap = new Dictionary<string, (int Byte, int Bit, bool IsPwm, int FrameIdx, int DutyByte)>(StringComparer.Ordinal);

            // 先匹配 SA5290x 内部 PWM H 桥（2 bit 方向 + 共用占空比字节），其占空比行也会命中 PWM 正则
            foreach (Match m in _testOutputSa5290xRe.Matches(body))
            {
                string body0 = m.Groups["body0"].Value;
                if (!body0.Contains("g_u8_hwa_test_msg", StringComparison.Ordinal))
                    continue; // 通用 H 桥（TLE9210X_HIGH），交给下面 3c 分支

                if (!TryParseField(m, "frame", isHex: false, result, "HWA_vTestOutput(SA5290x)", out int frameIdx)) continue;
                if (!TryParseField(m, "byte", isHex: false, result, "HWA_vTestOutput(SA5290x)", out int byteIdx)) continue;
                if (!TryParseField(m, "bit0", isHex: false, result, "HWA_vTestOutput(SA5290x)", out int bit0)) continue;
                if (!TryParseField(m, "bit1", isHex: false, result, "HWA_vTestOutput(SA5290x)", out int bit1)) continue;

                var members = _hBridgeDutyMemberRe.Matches(body0);
                int dutyByte = -1;
                foreach (Match mm in members)
                {
                    if (mm.Groups["dbyte"].Success)
                    {
                        int.TryParse(mm.Groups["dbyte"].Value, out dutyByte);
                        break;
                    }
                }

                if (members.Count < 2 || dutyByte < 0)
                {
                    result.Warnings.Add("HWA_vTestOutput(SA5290x): 占空比 H 桥组成员/占空比字节不完整，已跳过该组");
                    continue;
                }

                // 方向位标识「被驱动给占空比」的成员：body0 中整字节传值成员 → bit0（本分支驱动它），
                // 同分支内被拉低的成员 → bit1（它在 else if 分支里才是被驱动端）
                for (int i = 0; i < members.Count; i++)
                {
                    Match mm = members[i];
                    string enumId = mm.Groups["enum"].Value;
                    int bit = mm.Groups["dbyte"].Success ? bit0 : bit1;
                    testMap[enumId] = (byteIdx, bit, false, frameIdx, dutyByte);
                }
            }

            // 再匹配 PWM 输出（每通道1字节，bit=0）
            foreach (Match m in _testOutputPwmRe.Matches(body))
            {
                string enumId = m.Groups["enum"].Value;
                if (testMap.ContainsKey(enumId)) continue; // 已由 SA5290x 占空比 H 桥解析
                if (!TryParseField(m, "frame", isHex: false, result, "HWA_vTestOutput(PWM)", out int frameIdx)) continue;
                if (!TryParseField(m, "byte", isHex: false, result, "HWA_vTestOutput(PWM)", out int byteIdx)) continue;
                testMap[enumId] = (byteIdx, 0, true, frameIdx, -1);
            }

            // 再匹配数字输出（位解包）
            foreach (Match m in _testOutputDigRe.Matches(body))
            {
                string enumId = m.Groups["enum"].Value;
                if (testMap.ContainsKey(enumId)) continue;
                if (!TryParseField(m, "frame", isHex: false, result, "HWA_vTestOutput(DIG)", out int frameIdx)) continue;
                if (!TryParseField(m, "byte", isHex: false, result, "HWA_vTestOutput(DIG)", out int byteIdx)) continue;
                if (!TryParseField(m, "bit", isHex: false, result, "HWA_vTestOutput(DIG)", out int bit)) continue;
                testMap[enumId] = (byteIdx, bit, false, frameIdx, -1);
            }

            // 最后匹配 H 桥三态组（if / else if / else + TLE9210X_LOW/HIGH/HIGHZ）
            foreach (Match m in _testOutputHBridgeRe.Matches(body))
            {
                if (m.Groups["body0"].Value.Contains("g_u8_hwa_test_msg", StringComparison.Ordinal))
                    continue; // SA5290x 占空比模板，已在上方解析

                if (!TryParseField(m, "frame", isHex: false, result, "HWA_vTestOutput(H桥)", out int frameIdx)) continue;
                if (!TryParseField(m, "byte", isHex: false, result, "HWA_vTestOutput(H桥)", out int byteIdx)) continue;
                if (!TryParseField(m, "bit0", isHex: false, result, "HWA_vTestOutput(H桥)", out int bit0)) continue;
                if (!TryParseField(m, "bit1", isHex: false, result, "HWA_vTestOutput(H桥)", out int bit1)) continue;

                // if 分支体按序含成员语句：TLE9210X_LOW → bit0、TLE9210X_HIGH → bit1
                var members = _hBridgeMemberRe.Matches(m.Groups["body0"].Value);
                if (members.Count == 0)
                {
                    result.Warnings.Add("HWA_vTestOutput(H桥): 组内成员全部缺失，已跳过该 H 桥组");
                    continue;
                }
                if (members.Count == 1)
                {
                    result.Warnings.Add("HWA_vTestOutput(H桥): 组成员不足 2 个（可能有成员未勾选）");
                }

                foreach (Match mm in members)
                {
                    string enumId = mm.Groups["enum"].Value;
                    int bit = mm.Groups["level"].Value == "LOW" ? bit0 : bit1;
                    testMap[enumId] = (byteIdx, bit, false, frameIdx, -1);
                }
            }

            // 存储到 OutputTestSignals 临时字段（供 MergeOutputSignals 合并）
            // 使用 OutputSignals 列表中 TestByteIdx == -1 的项匹配，或新增
            foreach (var kv in testMap)
            {
                // 查找已有的 OutputSignal（来自 OutputMonitor）
                var existing = result.OutputSignals.Find(s => s.EnumId == kv.Key);
                if (existing != null)
                {
                    existing.TestFrameIndex = kv.Value.FrameIdx;
                    existing.TestByteIdx = kv.Value.Byte;
                    existing.TestBitOffset = kv.Value.Bit;
                    existing.TestDutyByteIdx = kv.Value.DutyByte;
                    // PWM 标记以 HWA_vTestOutput 形态为准（整字节传值 = PWM 通道，掩码位解包 = 数字输出），
                    // OutputMonitor 侧不产出该标记（三元归一化形态与 PWM 无关）
                    if (kv.Value.IsPwm) existing.IsPwm = true;
                }
                else
                {
                    // 仅在 Test 中出现，Monitor 中无
                    result.OutputSignals.Add(new ParsedOutputSignal
                    {
                        EnumId = kv.Key,
                        FrameIndex = 0,
                        IsPwm = kv.Value.IsPwm,
                        TestFrameIndex = kv.Value.FrameIdx,
                        TestByteIdx = kv.Value.Byte,
                        TestBitOffset = kv.Value.Bit,
                        TestDutyByteIdx = kv.Value.DutyByte,
                        MonitorByteIdx = -1,
                        MonitorBitOffset = -1,
                    });
                    result.Warnings.Add($"HWA_vTestOutput: 信号 {kv.Key} 在 OutputMonitor 中未找到对应 Monitor 位置");
                }
            }

            // 构建 TestFrameInfo
            foreach (var kv in testFrameMap)
            {
                int frameIdx = ExtractFrameIndex(kv.Key, "g_u8_hwa_test_msg");
                result.OutputTestFrames.Add(new ParsedTestFrameInfo
                {
                    TestFrameIndex = frameIdx,
                    FrameIndex = frameIdx,
                    CanId = kv.Value.CanId,
                    CanIdHex = $"0x{kv.Value.CanId:X}",
                    IsCanFd = kv.Value.IsCanFd,
                    DataLength = kv.Value.DataLength,
                    ArrayName = kv.Key,
                });
            }
        }

        // ──────────────────────────────────────────────────────────────── 模式4：AdcMonitor

        private static void ParseAdcMonitor(string body, Dictionary<string, int> arraySizes,
            Dictionary<string, (int CanId, bool IsCanFd)> pduMap, ParsedIoResult result)
        {
            var frameCanIds = BuildFrameCanIdMap(body, "s_au8_AdcData", pduMap, result);

            // MCU ADC
            foreach (Match m in _adcMcuRe.Matches(body))
            {
                if (!TryParseField(m, "frame", isHex: false, result, "AdcMonitor(MCU)", out int frameIdx)) continue;
                if (!TryParseField(m, "byte", isHex: false, result, "AdcMonitor(MCU)", out int byteIdx)) continue;
                result.AdcSignals.Add(new ParsedAdcSignal
                {
                    EnumId = m.Groups["enum"].Value,
                    FrameIndex = frameIdx,
                    ByteIdx = byteIdx,
                    BitOffset = 0,
                    AdcType = "MCU",
                });
            }

            // MUX ADC
            // 注意：MUX 信号的 EnumId 需要组合为 "AN_MUX_x,MUX_CHy" 格式，
            // 因为同一个 AN_MUX_x 会有多个 MUX_CHy 通道，必须区分。
            foreach (Match m in _adcMuxRe.Matches(body))
            {
                if (!TryParseField(m, "frame", isHex: false, result, "AdcMonitor(MUX)", out int frameIdx)) continue;
                if (!TryParseField(m, "byte", isHex: false, result, "AdcMonitor(MUX)", out int byteIdx)) continue;
                result.AdcSignals.Add(new ParsedAdcSignal
                {
                    EnumId = $"{m.Groups["enum"].Value},{m.Groups["ch"].Value}",
                    FrameIndex = frameIdx,
                    ByteIdx = byteIdx,
                    BitOffset = 0,
                    AdcType = "MUX",
                });
            }

            // 构建 FrameInfo
            foreach (var (arrName, canId, isFd) in frameCanIds)
            {
                int frameIdx = ExtractFrameIndex(arrName, "s_au8_AdcData");
                int dataLen = arraySizes.TryGetValue(arrName, out var sz) ? sz : 0;
                result.AdcFrames.Add(new ParsedFrameInfo
                {
                    FrameIndex = frameIdx,
                    CanId = canId,
                    CanIdHex = $"0x{canId:X}",
                    IsCanFd = isFd,
                    DataLength = dataLen,
                    ArrayName = arrName,
                });
            }

            if (result.AdcFrames.Count == 0)
            {
                foreach (var arr in arraySizes.Keys)
                {
                    if (!arr.StartsWith("s_au8_AdcData", StringComparison.Ordinal)) continue;
                    int frameIdx = ExtractFrameIndex(arr, "s_au8_AdcData");
                    result.AdcFrames.Add(new ParsedFrameInfo
                    {
                        FrameIndex = frameIdx,
                        CanId = 0,
                        CanIdHex = "0x0",
                        IsCanFd = false,
                        DataLength = arraySizes[arr],
                        ArrayName = arr,
                    });
                    result.Warnings.Add($"AdcMonitor: 数组 {arr} 未找到 s_pduInfo.id 关联，CanId=0");
                }
            }
        }

        // ──────────────────────────────────────────────────────────────── 合并 Output 信号

        private static void MergeOutputSignals(ParsedIoResult result)
        {
            // 移除在 HWA_vTestOutput 中无对应 Test 位置的信号（被注释掉或未定义）
            for (int i = result.OutputSignals.Count - 1; i >= 0; i--)
            {
                var sig = result.OutputSignals[i];
                if (sig.TestByteIdx == -1)
                {
                    result.Warnings.Add($"已移除信号 {sig.EnumId}：在 HWA_vTestOutput 中未找到对应 Test 位置（可能被注释掉）");
                    result.OutputSignals.RemoveAt(i);
                }
            }
        }

        // ──────────────────────────────────────────────────────────────── 辅助方法

        /// <summary>
        /// 过滤 C 源码注释和条件编译排除块：
        ///   1. 移除块注释 /* ... */（支持多行）
        ///   2. 移除行注释 //...
        ///   3. 移除 #if 0 ... #endif 预处理条件编译块（支持嵌套）
        /// 避免被注释掉的代码行被正则误匹配为有效信号。
        /// </summary>
        private static string StripComments(string source)
        {
            // 1. 移除块注释 /* ... */（支持多行，非贪婪匹配）
            source = Regex.Replace(source, @"/\*[\s\S]*?\*/", " ");
            // 2. 移除行注释 //...
            source = Regex.Replace(source, @"//[^\r\n]*", string.Empty);
            // 3. 移除 #if 0 ... #endif 块（支持嵌套 #if/#ifdef/#ifndef）
            source = RemoveIf0Blocks(source);
            return source;
        }

        /// <summary>
        /// 移除 #if 0 ... #endif 预处理条件编译块，支持嵌套 #if/#ifdef/#ifndef。
        /// 仅匹配值为 0 的 #if 指令（如 #if 0），不处理 #ifdef/#ifndef。
        /// </summary>
        private static string RemoveIf0Blocks(string source)
        {
            var sb = new StringBuilder(source.Length);
            var lines = source.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
            int ifNestCount = -1;  // -1: 不在 #if 0 块内; >=0: 在 #if 0 块内的嵌套深度

            foreach (var line in lines)
            {
                string trimmed = line.TrimStart();

                if (ifNestCount >= 0)
                {
                    // 在 #if 0 块内，跟踪嵌套 #if/#ifdef/#ifndef 和 #endif
                    if (trimmed.StartsWith("#if", StringComparison.Ordinal))
                        ifNestCount++;
                    else if (trimmed.StartsWith("#endif", StringComparison.Ordinal))
                    {
                        ifNestCount--;
                        if (ifNestCount < 0)
                        {
                            ifNestCount = -1;  // 退出 #if 0 块
                            continue;  // 不输出配对的 #endif 行
                        }
                    }
                    continue;  // 跳过块内所有行
                }
                else
                {
                    // 不在 #if 0 块内，检查是否进入 #if 0
                    if (Regex.IsMatch(trimmed, @"^#if\s+0\s*$"))
                    {
                        ifNestCount = 0;  // 进入 #if 0 块
                        continue;  // 不输出 #if 0 行
                    }
                    sb.Append(line);
                    sb.Append('\n');
                }
            }

            return sb.ToString();
        }

        /// <summary>
        /// 从源文件全局提取 (arrName → CanId, IsCanFd) 映射。
        /// 扫描整个源文件中所有 s_pduInfo.sdu = arrName; 与 s_pduInfo.id = 0xXXX | CANIF_FD_FLAG; 配对，
        /// 作为 BuildFrameCanIdMap 的兜底查找表。
        /// 覆盖场景：sdu/id 配对在函数外（全局区/初始化函数）声明，函数体内无法闭合时兜底。
        /// </summary>
        private static Dictionary<string, (int CanId, bool IsCanFd)> ExtractPduMap(string source, ParsedIoResult result)
        {
            var dict = new Dictionary<string, (int CanId, bool IsCanFd)>(StringComparer.Ordinal);
            var sduMatches = _pduSduRe.Matches(source);
            var idMatches = _pduIdRe.Matches(source);

            foreach (Match sdu in sduMatches)
            {
                string arr = sdu.Groups["arr"].Value;

                // 找该 sdu 锚点之后第一个 id 表达式（全局顺序配对）
                Match? idMatch = null;
                foreach (Match m in idMatches)
                {
                    if (m.Index > sdu.Index) { idMatch = m; break; }
                }
                if (idMatch == null) continue;

                string expr = idMatch.Groups["expr"].Value;
                bool isFd = expr.Contains("CANIF_FD_FLAG", StringComparison.Ordinal);
                var hexMatch = _hexLiteralRe.Match(expr);
                if (!hexMatch.Success) continue;

                // P0-10：超长十六进制 CAN ID → 跳过该项并告警（无名字捕获组无法走 TryParseField，格式保持一致）
                if (!TryParseInt(hexMatch.Groups[1].Value, out int canId, isHex: true))
                {
                    result.Warnings.Add($"[PDU CanId] 跳过无效匹配（id 字段非法或溢出）: {Truncate(hexMatch.Value, 80)}");
                    continue;
                }
                // 首次出现为准（避免后续重复声明覆盖）
                if (!dict.ContainsKey(arr))
                    dict[arr] = (canId, isFd);
            }
            return dict;
        }

        /// <summary>
        /// 从函数体内提取 (arrName → CanId, IsCanFd) 映射，按数组前缀过滤。
        /// 采用混合策略：① 优先查 pduMap 全局表（覆盖 sdu/id 在函数外声明的场景）；
        /// ② 未命中时回退到函数 body 内重算（覆盖函数内闭合场景）。两者互补。
        /// </summary>
        private static List<(string ArrName, int CanId, bool IsCanFd)> BuildFrameCanIdMap(
            string body, string arrPrefix,
            Dictionary<string, (int CanId, bool IsCanFd)> pduMap, ParsedIoResult result)
        {
            var result2 = new List<(string, int, bool)>();
            var sduMatches = _pduSduRe.Matches(body);
            var idMatches = _pduIdRe.Matches(body);

            foreach (Match sdu in sduMatches)
            {
                string arr = sdu.Groups["arr"].Value;
                if (!arr.StartsWith(arrPrefix, StringComparison.Ordinal)) continue;

                // ① 优先查全局表（覆盖 sdu/id 配对在函数外声明的非典型布局）
                if (pduMap.TryGetValue(arr, out var entry))
                {
                    result2.Add((arr, entry.CanId, entry.IsCanFd));
                    continue;
                }

                // ② 回退：函数体内查找 sdu 锚点之后的第一个 id 表达式（函数内闭合场景）
                Match? idMatch = null;
                foreach (Match m in idMatches)
                {
                    if (m.Index > sdu.Index) { idMatch = m; break; }
                }
                if (idMatch == null) continue;

                string expr = idMatch.Groups["expr"].Value;
                bool isFd = expr.Contains("CANIF_FD_FLAG", StringComparison.Ordinal);
                var hexMatch = _hexLiteralRe.Match(expr);
                if (!hexMatch.Success) continue;

                // P0-10：超长十六进制 CAN ID → 跳过该项并告警（格式与 TryParseField 统一）
                if (!TryParseInt(hexMatch.Groups[1].Value, out int canId, isHex: true))
                {
                    result.Warnings.Add($"[{arrPrefix}] 跳过无效匹配（id 字段非法或溢出）: {Truncate(hexMatch.Value, 80)}");
                    continue;
                }
                result2.Add((arr, canId, isFd));
            }
            return result2;
        }

        /// <summary>
        /// 从数组名提取 FrameIndex（如 s_au8_inputData0 → 0）。
        /// </summary>
        private static int ExtractFrameIndex(string arrName, string prefix)
        {
            if (arrName.Length > prefix.Length)
            {
                string suffix = arrName.Substring(prefix.Length);
                if (int.TryParse(suffix, out int idx)) return idx;
            }
            return 0;
        }

        // ──────────────────────────── P0-10 修复：统一容错解析助手 ────────────────────────────

        /// <summary>
        /// 安全解析整数（十进制/十六进制，InvariantCulture）。
        /// 超长数字/非法格式返回 false——调用方经 <see cref="TryParseField"/> 统一跳过该条目，
        /// 不再因单个坏值中断整个解析。
        /// </summary>
        private static bool TryParseInt(string? text, out int value, bool isHex = false)
        {
            var style = isHex ? NumberStyles.HexNumber : NumberStyles.Integer;
            return int.TryParse(text, style, CultureInfo.InvariantCulture, out value);
        }

        /// <summary>
        /// 解析正则匹配中的整数字段；失败时记录统一格式的跳过告警并返回 false。
        /// <b>容错策略（跳过 + 告警）的唯一归属点</b>——所有模式解析共用，禁止在别处各自实现。
        /// </summary>
        /// <param name="m">正则匹配</param>
        /// <param name="groupName">数值捕获组名</param>
        /// <param name="isHex">是否为十六进制字段</param>
        /// <param name="result">解析结果（告警写入通道）</param>
        /// <param name="patternName">模式名（告警前缀）</param>
        /// <param name="value">解析出的整数值</param>
        /// <returns>true=解析成功；false=字段非法/溢出（调用方应跳过该匹配）</returns>
        private static bool TryParseField(Match m, string groupName, bool isHex,
            ParsedIoResult result, string patternName, out int value)
        {
            if (TryParseInt(m.Groups[groupName].Value, out value, isHex))
                return true;

            result.Warnings.Add($"[{patternName}] 跳过无效匹配（{groupName} 字段非法或溢出）: {Truncate(m.Value, 80)}");
            return false;
        }

        /// <summary>截断长文本用于告警显示。</summary>
        private static string Truncate(string text, int maxLen)
        {
            if (text == null || text.Length <= maxLen) return text ?? string.Empty;
            return text.Substring(0, maxLen) + "…";
        }
    }
}
