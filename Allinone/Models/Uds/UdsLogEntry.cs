using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using Prism.Mvvm;
using Allinone.Services.Uds;
using Allinone.Services.Uds.Core;

namespace Allinone.Models.Uds
{
    /// <summary>
    /// 诊断日志条目，用于页面列表绑定
    /// </summary>
    public partial class UdsLogEntry : BindableBase
    {
        private string _timestamp = string.Empty;
        public string Timestamp { get => _timestamp; set => SetProperty(ref _timestamp, value); }

        /// <summary>
        /// 时间显示（含毫秒）：Timestamp 形如 "HH:mm:ss.fff"，返回完整串以便日志展示毫秒。
        /// </summary>
        public string TimeDisplay
        {
            get
            {
                if (string.IsNullOrEmpty(_timestamp)) return string.Empty;
                return _timestamp;
            }
        }

        /// <summary>
        /// 剥离 CAN ID 显示中的 "(dlc=…)" 后缀（ISO-TP 帧日志格式）。
        /// 编译期生成正则（GeneratedRegex），无运行时解析开销。
        /// </summary>
        [GeneratedRegex(@"\(dlc=[^)]+\)")]
        private static partial Regex DlcSuffixRegex();

        private string _direction = string.Empty;

        /// <summary>
        /// 方向文本。设置时同步物化 CanIdDisplay / RequestCanId / ResponseCanId 缓存——
        /// 行容器在 ListBox 回收重建时反复渲染，每次渲染执行正则替换会产生大量
        /// 无效重复计算（批量日志风暴下放大 UI 卡滞），故改为"写入一次、渲染零成本"。
        /// </summary>
        public string Direction
        {
            get => _direction;
            set
            {
                if (SetProperty(ref _direction, value))
                {
                    _canIdDisplay = string.IsNullOrEmpty(value)
                        ? string.Empty
                        : DlcSuffixRegex().Replace(value, string.Empty);
                    ParseCanIds(value, ref _requestCanId, ref _responseCanId);
                    RaisePropertyChanged(nameof(CanIdDisplay));
                    RaisePropertyChanged(nameof(RequestCanId));
                    RaisePropertyChanged(nameof(ResponseCanId));
                }
            }
        }

        private string _canIdDisplay = string.Empty;

        /// <summary>CAN ID 显示文本（物化缓存，由 Direction 写入时预计算）。</summary>
        public string CanIdDisplay => _canIdDisplay;

        private string _requestCanId = string.Empty;
        private string _responseCanId = string.Empty;

        /// <summary>请求 CAN ID（Direction 中 Tx 段，大写十六进制，如 "7E4"）。</summary>
        public string RequestCanId => _requestCanId;

        /// <summary>响应 CAN ID（Direction 中 Rx 段，大写十六进制，如 "7EC"）。</summary>
        public string ResponseCanId => _responseCanId;

        /// <summary>
        /// 从 Direction（"{Tx:X}→{Rx:X}"，可含 "(dlc=…)" 后缀）解析请求/响应 CAN ID。
        /// 非法/无箭头（如错误行 ">>>"）回退为空字符串。
        /// </summary>
        private static void ParseCanIds(string direction, ref string requestCanId, ref string responseCanId)
        {
            if (string.IsNullOrEmpty(direction))
            {
                requestCanId = string.Empty;
                responseCanId = string.Empty;
                return;
            }

            var arrowIdx = direction.IndexOf('→');
            if (arrowIdx <= 0)
            {
                requestCanId = string.Empty;
                responseCanId = string.Empty;
                return;
            }

            requestCanId = DlcSuffixRegex().Replace(direction.Substring(0, arrowIdx), string.Empty).Trim();
            responseCanId = DlcSuffixRegex().Replace(direction.Substring(arrowIdx + 1), string.Empty).Trim();
        }

        private string _service = string.Empty;
        public string Service
        {
            get => _service;
            set { if (SetProperty(ref _service, value)) RaisePropertyChanged(nameof(ServiceDescription)); }
        }

        private string _requestData = string.Empty;
        public string RequestData
        {
            get => _requestData;
            set
            {
                if (SetProperty(ref _requestData, value))
                {
                    RaisePropertyChanged(nameof(ServiceDescription));
                    RaisePropertyChanged(nameof(RequestDataLength));
                    RaisePropertyChanged(nameof(RequestDataLines));
                }
            }
        }

        private string _responseData = string.Empty;
        public string ResponseData
        {
            get => _responseData;
            set { if (SetProperty(ref _responseData, value)) { RaisePropertyChanged(nameof(ResponseDataLength)); RaisePropertyChanged(nameof(ResponseDataLines)); } }
        }

        /// <summary>请求报文按每 8 字节一行换行后的等宽对齐文本。</summary>
        public string RequestDataLines => FormatHexLines(RequestData);

        /// <summary>响应报文按每 8 字节一行换行后的等宽对齐文本。</summary>
        public string ResponseDataLines => FormatHexLines(ResponseData);

        /// <summary>将十六进制字节串按每 8 字节一行拆行（以换行符连接），保持等宽字体下对齐。</summary>
        private static string FormatHexLines(string? hex)
        {
            if (string.IsNullOrWhiteSpace(hex)) return string.Empty;
            var parts = hex.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return string.Empty;

            var sb = new System.Text.StringBuilder(hex.Length + parts.Length);
            for (int i = 0; i < parts.Length; i++)
            {
                if (i > 0)
                    sb.Append(i % 8 == 0 ? '\n' : ' ');
                sb.Append(parts[i]);
            }
            return sb.ToString();
        }

        /// <summary>请求报文长度（字节数，统计请求行十六进制串的有效字节）。</summary>
        public int RequestDataLength => CountHexBytes(RequestData);

        /// <summary>响应报文长度（字节数，统计响应行十六进制串的有效字节）。</summary>
        public int ResponseDataLength => CountHexBytes(ResponseData);

        /// <summary>统计十六进制串中的有效字节数（按空白分隔，2 字符十六进制片段计 1 字节）。</summary>
        private static int CountHexBytes(string? hex)
        {
            if (string.IsNullOrEmpty(hex)) return 0;
            int count = 0;
            foreach (var part in hex.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                if (part.Length == 2 && byte.TryParse(part.AsSpan(), System.Globalization.NumberStyles.HexNumber, null, out _))
                    count++;
            }
            return count;
        }

        private string _responsePayload = string.Empty;
        public string ResponsePayload { get => _responsePayload; set => SetProperty(ref _responsePayload, value); }

        private UdsResponseStatus _status;
        public UdsResponseStatus Status
        {
            get => _status;
            set { if (SetProperty(ref _status, value)) RaisePropertyChanged(nameof(StatusDisplay)); }
        }

        /// <summary>NRC 码 (仅 Status=Negative 时有效)</summary>
        private byte? _nrcCode;
        public byte? NrcCode
        {
            get => _nrcCode;
            set { if (SetProperty(ref _nrcCode, value)) RaisePropertyChanged(nameof(StatusDisplay)); }
        }

        /// <summary>状态附加详情 (校验错误消息等)</summary>
        private string _statusDetail = string.Empty;
        public string StatusDetail
        {
            get => _statusDetail;
            set { if (SetProperty(ref _statusDetail, value)) RaisePropertyChanged(nameof(StatusDisplay)); }
        }

        private bool _isPositive;
        public bool IsPositive
        {
            get => _isPositive;
            set { if (SetProperty(ref _isPositive, value)) RaisePropertyChanged(nameof(StatusDisplay)); }
        }

        private long _pendingId;

        /// <summary>
        /// 两阶段发布关联 ID：阶段一（Pending，请求发送即上屏）与阶段二（最终结果）
        /// 携带同一 ID 配对，供 UI 原行补全；0 表示单阶段事件（发送前失败/SPR/错误行等）。
        /// </summary>
        public long PendingId { get => _pendingId; set => SetProperty(ref _pendingId, value); }

        private IReadOnlyList<IsoTpFrameLog> _frameLogs = Array.Empty<IsoTpFrameLog>();
        public IReadOnlyList<IsoTpFrameLog> FrameLogs
        {
            get => _frameLogs;
            set => SetProperty(ref _frameLogs, value);
        }

        /// <summary>状态列显示文本（三态：等待响应 Pending、正响应 Positive、其余 Negative）。</summary>
        public string StatusDisplay => Status == UdsResponseStatus.Pending
            ? "Pending"
            : IsPositive ? "Positive" : "Negative";

        /// <summary>
        /// 服务展示描述（标题行时间之后显示）。按 SID 查询 <see cref="UdsServiceRegistry"/>：
        /// 命中子功能 → "&lt; Service &gt;-->SubFunction"，命中服务无子功能 → "&lt; Service &gt;"，
        /// 未登记 SID → "0x{SID:X2}"。
        /// </summary>
        public string ServiceDescription
        {
            get
            {
                byte sid;
                string service = Service ?? string.Empty;
                if (service.Length < 3 || !byte.TryParse(
                        service.AsSpan(service.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? 2 : 0),
                        System.Globalization.NumberStyles.HexNumber,
                        null, out sid))
                    return string.Empty;

                var info = UdsServiceRegistry.Find(sid);
                if (info == null)
                    return $"0x{sid:X2}";

                var sub = ExtractSubFunctionByte(RequestData, sid);

                // 0x27 安全访问：状态机感知描述——奇数子功能=请求种子、偶数=验证密钥；
                // 安全等级 = (子功能+1)/2。与下拉框/执行逻辑（RequestSeed/SendKey 成对）一致。
                if (sid == 0x27 && sub.HasValue)
                {
                    int level = (sub.Value + 1) / 2;
                    string action = sub.Value % 2 == 1 ? "请求种子" : "验证密钥";
                    return $"< {info.Value.Name} ---> 安全访问{level}{action} >";
                }

                if (sub.HasValue && info.Value.SubFunctions.TryGetValue(sub.Value, out var subName))
                    return $"< {info.Value.Name} ---> {subName} >";

                return $"< {info.Value.Name} >";
            }
        }

        /// <summary>
        /// 从请求报文十六进制串定位 SID 字节之后的子功能字节；
        /// 解析失败 / 缺少后继字节 / 找不到 SID 时返回 null。
        /// </summary>
        private static byte? ExtractSubFunctionByte(string requestData, byte sid)
        {
            if (string.IsNullOrEmpty(requestData)) return null;

            int? sidIndex = null;
            int count = 0;
            foreach (var part in requestData.Split(' '))
            {
                if (byte.TryParse(part.AsSpan().Trim(), System.Globalization.NumberStyles.HexNumber, null, out var b))
                {
                    if (b == sid) { sidIndex = count; }
                    else if (sidIndex.HasValue) { return b; } // SID 之后的首个字节视作子功能
                    count++;
                }
            }
            return null;
        }
    }
}
