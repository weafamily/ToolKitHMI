using System;
using System.Text;
using ToolKitHMI.Services.Uds.Interfaces;

namespace ToolKitHMI.Services.Uds.Services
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

        public override byte[] BuildRequest(UdsServiceContext context)
        {
            byte subFn = context.SubFunctionId ?? 0x02;
            if (context.SuppressPositiveResponse) subFn |= 0x80;

            byte statusMask = context.DataPayload != null && context.DataPayload.Length >= 1
                ? context.DataPayload[0]
                : (byte)0x00;

            // 0x0A (reportSupportedDTCs) 无需状态掩码，请求格式: 19 0A
            if ((subFn & 0x7F) == 0x0A)
                return new byte[] { SupportedSid, subFn };

            // 其他子功能: 19 [subFn] [statusMask]
            return new byte[] { SupportedSid, subFn, statusMask };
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
        /// 响应: 59 [subFn] [availabilityMask?] [DTC_H DTC_M DTC_L Status]...
        ///   0x02 有 availabilityMask，DTC 列表从 data[3] 开始
        ///   0x0A 无 availabilityMask，DTC 列表从 data[2] 开始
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
                sb.AppendLine($"  [{i + 1}] DTC: {dtcCode} | 状态: 0x{status:X2} ({statusDesc})");
            }

            return sb.ToString().TrimEnd();
        }

        /// <summary>
        /// 0x03 reportDTCSnapshotIdentification
        /// 响应: 59 03 [DTC_H DTC_M DTC_L] [numOfRecords] [recordNum1] [recordNum2]...
        /// </summary>
        private static string ParseSnapshotIdentification(byte[] data)
        {
            if (data.Length < 5)
                return "快照标识响应数据不完整";

            string dtcCode = $"{data[2]:X2}{data[3]:X2}{data[4]:X2}";
            int numRecords = data.Length > 5 ? data[5] : 0;

            var sb = new StringBuilder();
            sb.Append($"DTC {dtcCode} 快照标识: {numRecords} 个记录");
            if (numRecords > 0 && data.Length > 6)
            {
                var recordNums = new int[Math.Min(numRecords, data.Length - 6)];
                for (int i = 0; i < recordNums.Length; i++)
                    recordNums[i] = data[6 + i];
                sb.Append(" (编号: ");
                sb.Append(string.Join(", ", recordNums));
                sb.Append(')');
            }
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

            return $"DTC {dtcCode} 快照记录 | 状态: 0x{status:X2} ({FormatDtcStatus(status)}) | 数据: {dataLen} 字节";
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

            return $"DTC {dtcCode} 扩展数据 | 状态: 0x{status:X2} ({FormatDtcStatus(status)}) | 数据: {dataLen} 字节";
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

            int startIndex = 3;
            int remaining = responseUds.Length - startIndex;

            if (remaining < 4)
                return string.Empty;

            int dtcCount = remaining / 4;
            var sb = new StringBuilder();
            sb.Append($"DTC Number:{dtcCount}");
            sb.AppendLine();

            for (int i = 0; i < dtcCount; i += 2)
            {
                int offset1 = startIndex + i * 4;
                byte dtcHigh1 = responseUds[offset1];
                byte dtcMid1 = responseUds[offset1 + 1];
                byte dtcLow1 = responseUds[offset1 + 2];
                byte status1 = responseUds[offset1 + 3];

                string dtcHex1 = $"${dtcHigh1:X2}{dtcMid1:X2}{dtcLow1:X2}";
                string statusHex1 = $"{status1:X2}";

                if (i + 1 < dtcCount)
                {
                    int offset2 = startIndex + (i + 1) * 4;
                    byte dtcHigh2 = responseUds[offset2];
                    byte dtcMid2 = responseUds[offset2 + 1];
                    byte dtcLow2 = responseUds[offset2 + 2];
                    byte status2 = responseUds[offset2 + 3];

                    string dtcHex2 = $"${dtcHigh2:X2}{dtcMid2:X2}{dtcLow2:X2}";
                    string statusHex2 = $"{status2:X2}";

                    sb.AppendLine($"{dtcHex1} {statusHex1} ### {dtcHex2} {statusHex2}");
                }
                else
                {
                    sb.Append($"{dtcHex1} {statusHex1}");
                }
            }

            return sb.ToString();
        }
    }
}
