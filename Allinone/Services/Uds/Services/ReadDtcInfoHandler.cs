using System;
using System.Text;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Uds.Common;

namespace Allinone.Services.Uds.Services
{
    /// <summary>
    /// <b>策略: SID 0x19 — 读取 DTC 信息 (ReadDTCInformation)</b>
    ///
    /// 支持的子功能 (ISO 14229-1):
    ///   0x01 reportNumberOfDTCByStatusMask  — 按状态掩码报告 DTC 数量
    ///   0x02 reportDTCByStatusMask          — 按状态掩码报告 DTC 列表
    ///   0x03 reportDTCSnapshotIdentification — 报告 DTC 快照标识
    ///   0x04 reportDTCSnapshotRecordByDTCNumber — 按 DTC 编号报告快照记录
    ///   0x06 reportDTCExtDataRecordByDTCNumber — 按 DTC 编号报告扩展数据记录
    ///   0x0A reportSupportedDTCs            — 报告支持的 DTC
    /// </summary>
    public class ReadDtcInfoHandler : UdsServiceHandlerBase
    {
        public override byte SupportedSid => 0x19;
        public override string ServiceName => "读取 DTC 信息 (0x19)";

        /// <summary>
        /// ISO 14229-1:2020 — 0x19 各子功能的请求参数长度校验：
        ///   0x01/0x02 → 0 或 1 字节 DTCStatusMask
        ///   0x03     → 无参数
        ///   0x04/0x06 → DTCMaskRecord(4 字节) + 记录号(1 字节)
        ///   0x0A     → 无参数
        /// 未显式选择子功能时拒绝发送，不再默认使用 0x02。
        /// </summary>
        public override string? ValidateRequest(UdsServiceContext context)
        {
            if (!context.SubFunctionId.HasValue)
            {
                return "0x19 读取 DTC 信息必须显式选择子功能；" +
                       "已拒绝发送，不会默认使用 0x02";
            }

            byte pureSubFn = (byte)(context.SubFunctionId.Value & 0x7F);
            int payloadLength = context.DataPayload?.Length ?? 0;

            switch (pureSubFn)
            {
                case 0x01:
                case 0x02:
                    return payloadLength <= 1
                        ? null
                        : $"0x19 {pureSubFn:X2} 只接受 0 或 1 字节状态掩码（当前 {payloadLength} 字节）";
                case 0x03:
                case 0x0A:
                    return payloadLength == 0
                        ? null
                        : $"0x19 {pureSubFn:X2} 请求不允许携带参数（当前 {payloadLength} 字节）";
                case 0x04:
                case 0x06:
                    return payloadLength == 5
                        ? null
                        : $"0x19 {pureSubFn:X2} 请求必须为 5 字节" +
                          $"（DTCMaskRecord 4 字节 + 记录号 1 字节，当前 {payloadLength} 字节）";
                default:
                    // 未在此处约束的子功能保持按用户输入发送（解析器未覆盖，避免误拒绝）
                    return null;
            }
        }

        public override byte[] BuildRequest(UdsServiceContext context)
        {
            var validationError = ValidateRequest(context);
            if (validationError != null)
                throw new InvalidOperationException(validationError);

            byte subFn = context.SubFunctionId!.Value;
            if (context.SuppressPositiveResponse) subFn |= 0x80;
            byte pureSubFn = (byte)(subFn & 0x7F);

            // 0x0A (reportSupportedDTCs) 无参数，请求格式: 19 0A
            if (pureSubFn == 0x0A)
                return new byte[] { SupportedSid, subFn };

            // 0x01/0x02: 状态掩码类（0 或 1 字节）
            if (pureSubFn == 0x01 || pureSubFn == 0x02)
            {
                byte statusMask = context.DataPayload != null && context.DataPayload.Length >= 1
                    ? context.DataPayload[0]
                    : (byte)0x00;
                return new byte[] { SupportedSid, subFn, statusMask };
            }

            // 0x03: 无参数；0x04/0x06: DTCMaskRecord(4) + 记录号(1)，参数已在 ValidateRequest 校验
            byte[] payload = context.DataPayload ?? Array.Empty<byte>();
            byte[] req = new byte[2 + payload.Length];
            req[0] = SupportedSid;
            req[1] = subFn;
            if (payload.Length > 0)
                Array.Copy(payload, 0, req, 2, payload.Length);
            return req;
        }

        protected override UdsServiceResult ParsePositiveResponse(byte[] data, UdsServiceContext context)
        {
            // data[0] = 0x59 (SID | 0x40)
            // data[1] = 子功能
            byte subFn = context.SubFunctionId ?? (data.Length > 1 ? data[1] : (byte)0x02);
            byte pureSubFn = (byte)(subFn & 0x7F); // 去掉 SPR 位

            string message = pureSubFn switch
            {
                0x01 => ParseNumberOfDtc(data),
                0x02 => ParseDtcList(data, hasAvailabilityMask: true),
                // P2-10 修正（2026-08-02）：0x0A (reportSupportedDTCs) **含 DTCStatusAvailabilityMask**
                //（ISO 14229-1:2020 Table A.31——59 0A DTCStatusAvailabilityMask [DTCAndStatusRecord...]，
                // 与 0x02 同结构，DTC 从 data[3] 开始；此前被错误注释误导改为无 mask 导致解析错位）
                0x0A => ParseDtcList(data, hasAvailabilityMask: true),
                0x03 => ParseSnapshotIdentification(data),
                0x04 => ParseSnapshotRecord(data),
                0x06 => ParseExtendedDataRecord(data),
                _ => $"DTC 信息已返回 (子功能 0x{pureSubFn:X2})"
            };

            return UdsServiceResult.SuccessResult(SupportedSid, message, HexDump(data));
        }

        /// <summary>
        /// 0x01 reportNumberOfDTCByStatusMask
        /// 响应: 59 01 [availabilityMask] [formatId] [count_H] [count_L]
        /// </summary>
        private static string ParseNumberOfDtc(byte[] data)
        {
            if (data.Length < 6)
                return "DTC 数量响应数据不完整";

            byte availMask = data[2];
            byte formatId = data[3];
            int count = (data[4] << 8) | data[5];

            string formatName = formatId switch
            {
                0x00 => "ISO 14229 (UDS)",
                0x01 => "ISO 14230 (KWP-2000)",
                0x02 => "SAE J1939",
                _ => $"0x{formatId:X2}"
            };

            return $"DTC 数量: {count} | 格式: {formatName} | 可用掩码: 0x{availMask:X2}";
        }

        /// <summary>
        /// 0x02 reportDTCByStatusMask / 0x0A reportSupportedDTCs
        /// 响应: 59 [subFn] [availabilityMask] [DTC_H DTC_M DTC_L Status]...
        ///   P2-10 修正：**0x02 与 0x0A 均含 availabilityMask**（ISO 14229-1:2020 Table A.31——
        ///   reportSupportedDTCs 正响应 = 59 0A DTCStatusAvailabilityMask [DTCAndStatusRecord...]），
        ///   DTC 列表均从 data[3] 开始；0x0B reportFirstTestFailedDTC 才是无 mask 的子功能。
        /// 每个 DTC = 3 字节 DTC 码 + 1 字节状态 = 4 字节
        /// </summary>
        private static string ParseDtcList(byte[] data, bool hasAvailabilityMask)
        {
            int startIndex = hasAvailabilityMask ? 3 : 2;
            int remaining = data.Length - startIndex;

            if (remaining < 4)
                return hasAvailabilityMask
                    ? $"DTC 列表为空 (可用掩码: 0x{(data.Length > 2 ? data[2] : 0):X2})"
                    : "DTC 列表为空";

            int dtcCount = remaining / 4;
            var sb = new StringBuilder(dtcCount * 60);
            sb.AppendLine($"共 {dtcCount} 个 DTC:");

            if (hasAvailabilityMask && data.Length > 2)
                sb.AppendLine($"  (状态可用掩码: 0x{data[2]:X2})");

            for (int i = 0; i < dtcCount; i++)
            {
                int offset = startIndex + i * 4;
                string dtcCode = $"{data[offset]:X2}{data[offset + 1]:X2}{data[offset + 2]:X2}";
                byte status = data[offset + 3];
                string statusDesc = FormatDtcStatus(status);
                sb.AppendLine($"  [{i + 1}] DTC: {dtcCode} | {DtcDescribe(data[offset], data[offset + 1], data[offset + 2])} | 状态: 0x{status:X2} ({statusDesc})");
            }

            return sb.ToString().TrimEnd();
        }

        /// <summary>
        /// 0x03 reportDTCSnapshotIdentification
        /// 响应: 59 03 [DTC_H DTC_M DTC_L SnapshotRecordNumber]×N
        ///   ISO 14229-1 该子功能**没有单独的记录数量字节**：响应由若干 4 字节记录组成，
        ///   记录数 = (data.Length - 2) / 4。此前把首条记录的第 4 字节（快照记录号）当作
        ///   "记录数量"，并据此读取后续编号，导致记录数量统计错误。
        /// </summary>
        private static string ParseSnapshotIdentification(byte[] data)
        {
            if (data.Length < 6)
                return "快照标识响应数据不完整";

            int recordCount = (data.Length - 2) / 4;
            var sb = new StringBuilder();
            sb.Append($"DTC 快照标识: {recordCount} 个记录");
            for (int i = 0; i < recordCount; i++)
            {
                int offset = 2 + i * 4;
                string dtcCode = $"{data[offset]:X2}{data[offset + 1]:X2}{data[offset + 2]:X2}";
                byte recordNumber = data[offset + 3];
                sb.Append(i == 0 ? " (DTC: " : ", DTC: ").Append(dtcCode)
                  .Append(" 记录号: ").Append(recordNumber);
            }
            sb.Append(')');
            return sb.ToString();
        }

        /// <summary>
        /// 0x04 reportDTCSnapshotRecordByDTCNumber
        /// 响应: 59 04 [DTC_H DTC_M DTC_L] [status] [numOfDIDs] [DID_H DID_L numOfData data...]
        /// </summary>
        private static string ParseSnapshotRecord(byte[] data)
        {
            if (data.Length < 6)
                return "快照记录响应数据不完整";

            string dtcCode = $"{data[2]:X2}{data[3]:X2}{data[4]:X2}";
            byte status = data[5];
            int dataLen = data.Length - 6;

            return $"DTC {dtcCode} 快照记录 | {DtcDescribe(data[2], data[3], data[4])} | 状态: 0x{status:X2} ({FormatDtcStatus(status)}) | 数据: {dataLen} 字节";
        }

        /// <summary>
        /// 0x06 reportDTCExtDataRecordByDTCNumber
        /// 响应: 59 06 [DTC_H DTC_M DTC_L] [status] [extDataRecordNumber] [extData...]
        /// </summary>
        private static string ParseExtendedDataRecord(byte[] data)
        {
            if (data.Length < 6)
                return "扩展数据记录响应数据不完整";

            string dtcCode = $"{data[2]:X2}{data[3]:X2}{data[4]:X2}";
            byte status = data[5];
            int dataLen = data.Length - 6;

            return $"DTC {dtcCode} 扩展数据 | {DtcDescribe(data[2], data[3], data[4])} | 状态: 0x{status:X2} ({FormatDtcStatus(status)}) | 数据: {dataLen} 字节";
        }

        /// <summary>
        /// 按 DTC 3 字节码查描述库，未收录时统一显示「未定义的故障码」。
        /// 描述库随 UDS 配置加载（DtcDescriptions 节），未收录时回退「未定义的故障码」。
        /// </summary>
        private static string DtcDescribe(byte high, byte mid, byte low)
        {
            uint code = (uint)((high << 16) | (mid << 8) | low);
            string description = DtcDescriptionCatalog.Describe(code);
            return string.IsNullOrEmpty(description) ? "未定义的故障码" : description;
        }

        /// <summary>
        /// 格式化 DTC 状态字节 (ISO 14229-1 DTCStatusMask)
        /// </summary>
        private static string FormatDtcStatus(byte status)
        {
            var bits = new System.Collections.Generic.List<string>();

            if ((status & 0x01) != 0) bits.Add("TestFailed");
            if ((status & 0x02) != 0) bits.Add("TestFailedThisCycle");
            if ((status & 0x04) != 0) bits.Add("Pending");
            if ((status & 0x08) != 0) bits.Add("Confirmed");
            if ((status & 0x10) != 0) bits.Add("NotCompletedSinceClear");
            if ((status & 0x20) != 0) bits.Add("FailedSinceClear");
            if ((status & 0x40) != 0) bits.Add("NotCompletedThisCycle");
            if ((status & 0x80) != 0) bits.Add("WarningRequested");

            return bits.Count > 0 ? string.Join("|", bits) : "无状态位";
        }

        private static string GetDtcDescription(byte high, byte mid, byte low)
        {
            byte dtcType = (byte)(high >> 6);
            switch (dtcType)
            {
                case 0: return "P-动力系统故障码";
                case 1: return "B-车身系统故障码";
                case 2: return "C-底盘系统故障码";
                case 3: return "U-网络通信故障码";
                default: return "未定义的故障码";
            }
        }

        public static string ParseDtcInfoForDisplay(byte[] responseUds)
        {
            if (responseUds == null || responseUds.Length == 0 || responseUds[0] != 0x59)
                return string.Empty;

            byte subFn = responseUds.Length > 1 ? responseUds[1] : (byte)0x02;
            byte pureSubFn = (byte)(subFn & 0x7F);

            if (pureSubFn != 0x02 && pureSubFn != 0x0A)
                return string.Empty;

            // P2-10 修正：0x02 与 0x0A 均含 availabilityMask（ISO 14229-1:2020 Table A.31）——
            // DTC 列表均从 data[3] 开始（此前被错误注释误导改为 0x0A 从 data[2]，导致解析错位）
            int startIndex = 3;
            int remaining = responseUds.Length - startIndex;

            if (remaining < 4)
                return string.Empty;

            int dtcCount = remaining / 4;
            var sb = new StringBuilder();
            sb.Append($"DTC Number:{dtcCount}");
            sb.AppendLine();

            for (int i = 0; i < dtcCount; i++)
            {
                int offset = startIndex + i * 4;
                byte dtcHigh = responseUds[offset];
                byte dtcMid = responseUds[offset + 1];
                byte dtcLow = responseUds[offset + 2];
                byte status = responseUds[offset + 3];

                string dtcHex = $"${dtcHigh:X2}{dtcMid:X2}{dtcLow:X2}";
                string statusHex = $"{status:X2}";

                sb.AppendLine($"{dtcHex} {statusHex}");
            }

            return sb.ToString();
        }
    }
}
