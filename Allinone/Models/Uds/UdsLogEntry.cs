using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using Prism.Mvvm;
using Allinone.Services.Uds;
using Allinone.Services.Uds.Common;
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
        /// 日志卡片序号（从 1 开始，按上屏顺序递增；清空日志后重新从 1 计数）。
        /// 由 ViewModel 在入列前赋值，列表裁剪/回收不影响已分配序号。
        /// </summary>
        public int Sequence { get; set; }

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
            set
            {
                if (SetProperty(ref _service, value))
                {
                    _serviceDescription = null;
                    RaisePropertyChanged(nameof(ServiceDescription));
                    RaisePropertyChanged(nameof(ServiceNameDisplay));
                    RaisePropertyChanged(nameof(SubFunctionDisplay));
                    RaiseResponseDetailChanged();
                }
            }
        }

        private ParameterNameCatalog _nameCatalog = ParameterNameCatalog.Empty;

        /// <summary>
        /// 参数名称目录（由 ViewModel 在日志入列前按当前配置注入）。
        /// 未注入时退化为仅显示十六进制；注入后使已冻结的描述快照失效并重算。
        /// </summary>
        public ParameterNameCatalog NameCatalog
        {
            get => _nameCatalog;
            set
            {
                var catalog = value ?? ParameterNameCatalog.Empty;
                if (ReferenceEquals(_nameCatalog, catalog)) return;

                _nameCatalog = catalog;
                _serviceDescription = null;
                RaisePropertyChanged(nameof(ServiceDescription));
                RaisePropertyChanged(nameof(ServiceNameDisplay));
                RaisePropertyChanged(nameof(SubFunctionDisplay));
            }
        }

        private string _requestData = string.Empty;
        public string RequestData
        {
            get => _requestData;
            set
            {
                if (SetProperty(ref _requestData, value))
                {
                    _serviceDescription = null;
                    RaisePropertyChanged(nameof(ServiceDescription));
                    RaisePropertyChanged(nameof(ServiceNameDisplay));
                    RaisePropertyChanged(nameof(SubFunctionDisplay));
                    RaisePropertyChanged(nameof(RequestDataLength));
                    RefreshRequestDataLines();
                }
            }
        }

        private string _responseData = string.Empty;
        public string ResponseData
        {
            get => _responseData;
            set
            {
                if (SetProperty(ref _responseData, value))
                {
                    RaisePropertyChanged(nameof(ResponseDataLength));
                    RefreshResponseDataLines();
                }
            }
        }

        private string _requestDataLines = string.Empty;
        private IReadOnlyList<UdsLogFrameRow> _requestFrameRows = Array.Empty<UdsLogFrameRow>();

        /// <summary>
        /// 请求报文显示行（物化缓存）。有帧日志时按“请求流”逐帧生成：
        /// 每帧首行带自身 CAN ID 与帧长，与响应列行格式一致（TX/RX 两列数据列自然对齐）；
        /// 无帧日志时回退为 RequestData 的 8 字节换行。
        /// </summary>
        public string RequestDataLines => _requestDataLines;

        /// <summary>
        /// 请求报文逐行显示模型：与 <see cref="ResponseFrameRows"/> 同一行格式与同一套渲染控件，
        /// 保证 TX/RX 两列（含流控帧行）起点与列宽完全一致。
        /// </summary>
        public IReadOnlyList<UdsLogFrameRow> RequestFrameRows => _requestFrameRows;

        private void RefreshRequestDataLines()
        {
            IReadOnlyList<UdsLogFrameRow> rows = BuildFrameRows(
                UdsMessageFormatter.SelectRequestFrames(FrameLogs), RequestData);
            _requestFrameRows = rows;
            _requestDataLines = JoinRowText(rows);

            RaisePropertyChanged(nameof(RequestFrameRows));
            RaisePropertyChanged(nameof(RequestDataLines));
        }

        private static string JoinRowText(IReadOnlyList<UdsLogFrameRow> rows)
        {
            var sb = new System.Text.StringBuilder();
            foreach (UdsLogFrameRow row in rows)
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(row.Text);
            }
            return sb.ToString();
        }

        private string _responseDataLines = string.Empty;

        /// <summary>
        /// 响应报文显示行（物化缓存：容器回收重建时零计算成本）。
        /// 有帧日志时按“响应交换流”逐帧生成：包含全部接收帧（含 0x78 中间响应段）
        /// 与测试端流控帧，每帧首行带自身 CAN ID 与帧长（帧长按字节数 HEX），
        /// 与标准总线数据流逐帧一致（首帧/连续帧/流控帧均自带 ID 与长度）；
        /// 超过 8 字节的帧按 8 字节续行并对齐到数据列。无帧日志时回退为 ResponseData 的 8 字节换行。
        /// </summary>
        public string ResponseDataLines => _responseDataLines;

        private IReadOnlyList<UdsLogFrameRow> _responseFrameRows = Array.Empty<UdsLogFrameRow>();

        /// <summary>
        /// 响应报文逐行显示模型（含方向标记）：XAML 逐行渲染以按帧着色——
        /// 接收帧使用响应状态色（肯定绿/否定橙），发送方向流控帧（TX 30 xx）使用请求侧颜色，
        /// 与请求行（TX 帧）一致；`ResponseDataLines` 为同源的纯文本拼接。
        /// </summary>
        public IReadOnlyList<UdsLogFrameRow> ResponseFrameRows => _responseFrameRows;

        private void RefreshResponseDataLines()
        {
            IReadOnlyList<UdsLogFrameRow> rows = BuildFrameRows(
                UdsMessageFormatter.SelectExchangeFrames(FrameLogs), ResponseData);
            _responseFrameRows = rows;
            _responseDataLines = JoinRowText(rows);

            RaisePropertyChanged(nameof(ResponseFrameRows));
            RaisePropertyChanged(nameof(ResponseDataLines));
        }

        /// <summary>
        /// 逐帧显示行生成：每帧首行 "{CANID} {帧长} {数据}"（帧长按帧字节数 HEX，无省略、无前导缩进），
        /// 超过 8 字节按 8 字节续行并缩进对齐到数据列；无帧时回退到给定 hex 串的 8 字节换行（单行模型）。
        /// </summary>
        private static IReadOnlyList<UdsLogFrameRow> BuildFrameRows(
            IReadOnlyList<IsoTpFrameLog> frames, string fallbackHex)
        {
            if (frames.Count == 0)
            {
                return new[]
                {
                    new UdsLogFrameRow { Text = FormatHexLines(fallbackHex), IsTx = false }
                };
            }

            var rows = new List<UdsLogFrameRow>();
            // 中间响应段跟踪：接收方向每出现新的 SF/FF 即开启新段，
            // 净荷为 7F xx 78 的段标记为 ResponsePending（同段后续 CF 一并标记）
            bool pendingSegment = false;
            foreach (IsoTpFrameLog frame in frames)
            {
                byte[] raw = frame.RawData ?? Array.Empty<byte>();
                if (raw.Length == 0)
                    continue;

                string canId = frame.CanId.ToString("X");
                string frameLen = raw.Length.ToString("X2");
                int prefixLength = canId.Length + 1 + frameLen.Length + 1;
                bool isTx = frame.Direction == IsoTpFrameDirection.Send;
                bool isFlowControl = frame.Kind == IsoTpFrameKind.FlowControl;

                bool isResponsePending = false;
                if (!isTx && !isFlowControl)
                {
                    if (frame.Kind != IsoTpFrameKind.ConsecutiveFrame)
                        pendingSegment = IsResponsePendingFrame(raw);
                    isResponsePending = pendingSegment;
                }

                var current = new System.Text.StringBuilder();
                for (int i = 0; i < raw.Length; i++)
                {
                    if (i == 0)
                    {
                        current.Append(canId).Append(' ').Append(frameLen).Append(' ');
                    }
                    else if (i % 8 == 0)
                    {
                        // 续行对齐到帧数据列（与首行 CAN ID/帧长占位等宽）
                        rows.Add(new UdsLogFrameRow { Text = current.ToString(), IsTx = isTx, IsFlowControl = isFlowControl, IsResponsePending = isResponsePending });
                        current.Clear().Append(' ', prefixLength);
                    }
                    else
                    {
                        current.Append(' ');
                    }
                    current.Append(raw[i].ToString("X2"));
                }
                rows.Add(new UdsLogFrameRow { Text = current.ToString(), IsTx = isTx, IsFlowControl = isFlowControl, IsResponsePending = isResponsePending });
            }
            return rows;
        }

        /// <summary>判定接收帧是否为 NRC 0x78 (ResponsePending) 中间响应段（按剥离 PCI 后的净荷）。</summary>
        private static bool IsResponsePendingFrame(byte[] raw)
        {
            byte[] payload = UdsMessageFormatter.StripIsoTpPci(raw);
            return payload.Length >= 3 && payload[0] == 0x7F && payload[2] == 0x78;
        }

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
        public string ResponsePayload
        {
            get => _responsePayload;
            set
            {
                if (SetProperty(ref _responsePayload, value))
                    RaiseResponseDetailChanged();
            }
        }

        private UdsResponseStatus _status;
        public UdsResponseStatus Status
        {
            get => _status;
            set
            {
                if (SetProperty(ref _status, value))
                {
                    RaisePropertyChanged(nameof(StatusDisplay));
                    RaiseResponseDetailChanged();
                }
            }
        }

        /// <summary>NRC 码 (仅 Status=Negative 时有效)</summary>
        private byte? _nrcCode;
        public byte? NrcCode
        {
            get => _nrcCode;
            set
            {
                if (SetProperty(ref _nrcCode, value))
                {
                    RaisePropertyChanged(nameof(StatusDisplay));
                    RaiseResponseDetailChanged();
                }
            }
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
            set
            {
                if (SetProperty(ref _isPositive, value))
                {
                    RaisePropertyChanged(nameof(StatusDisplay));
                    RaiseResponseDetailChanged();
                }
            }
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
            set
            {
                if (SetProperty(ref _frameLogs, value))
                {
                    RefreshRequestDataLines();
                    RefreshResponseDataLines();
                }
            }
        }

        /// <summary>状态列显示文本（三态：等待响应 Pending、正响应 Positive、其余 Negative）。</summary>
        public string StatusDisplay => Status == UdsResponseStatus.Pending
            ? "Pending"
            : IsPositive ? "Positive" : "Negative";

        /// <summary>
        /// 服务展示描述（标题行时间之后显示）。按 SID 查询 <see cref="UdsServiceRegistry"/>：
        /// 命中子功能 → "[ Service --->SubFunction ]"，命中服务无子功能 → "[ Service ]"，
        /// 未登记 SID → "0x{SID:X2}"；非 SID 的上下文标识（VM 错误行）→ 固定文案，
        /// 其余不可解析文本 → 空串。
        /// 首次读取后冻结为快照：之后重载配置（预设/DID/RID 名称变化）不得改写历史日志行。
        /// </summary>
        public string ServiceDescription => _serviceDescription ??= BuildServiceDescription();

        /// <summary>描述快照缓存；Service / RequestData 变更时置空，下次读取按新报文重算并重新冻结。</summary>
        private string? _serviceDescription;

        private string BuildServiceDescription()
        {
            if (string.Equals(Service, "CmdSequence", StringComparison.Ordinal))
                return "[ Command Sequence ]";
            if (string.Equals(Service, "Stack", StringComparison.Ordinal))
                return "[ Protocol Stack ]";

            if (!TryParseSid(Service, out var sid))
                return string.Empty;

            var info = UdsServiceRegistry.Find(sid);
            if (info == null)
                return $"0x{sid:X2}";

            var sub = ExtractSubFunctionByte(RequestData, sid);

            // 0x27 安全访问：状态机感知描述——奇数子功能=请求种子、偶数=验证密钥。
            // 直接展示报文中的子功能字节（如 0x61/0x62），不做等级换算，
            // 避免 (子功能+1)/2 的推导值与实际发送值混淆。
            if (sid == 0x27 && sub.HasValue)
            {
                string action = sub.Value % 2 == 1 ? "请求种子" : "密钥验证";
                return $"[ {info.Value.Name} ---> 安全访问0x{sub.Value:X2}{action} ]";
            }

            // 0x31 例程控制：第二列仅展示例程标识符(RID)，不带子功能提示语，
            // 与 0x22/0x2E/0x2F 展示 DID 同口径（标识符文案与左侧下拉框 DisplayWithDid 一致）。
            if (sid == 0x31)
            {
                ushort? rid = ExtractRoutineId(RequestData, sid);
                if (rid.HasValue)
                    return $"[ {info.Value.Name} ---> {FormatParameterIdentifier(sid, rid.Value)} ]";
            }

            // 0x14 清除诊断信息：第二列展示 3 字节 groupOfDTC（0xFFFFFF 标注「全组」）
            if (sid == 0x14)
            {
                uint? group = ExtractGroupOfDtc(RequestData, sid);
                if (group.HasValue)
                {
                    string groupText = group.Value == 0xFFFFFF
                        ? "0xFFFFFF - 清除全组DTC"
                        : $"0x{group.Value:X6}";
                    return $"[ {info.Value.Name} ---> {groupText} ]";
                }
            }

            if (sub.HasValue && info.Value.SubFunctions.TryGetValue(sub.Value, out var subName))
                return $"[ {info.Value.Name} ---> {subName} ]";

            // 0x22/0x2E/0x2F：第二列展示报文中的 DID（0x22 可携带多个 DID），
            // 名称取自注入的 ParameterNameCatalog，未收录时仅显示十六进制。
            if (sid is 0x22 or 0x2E or 0x2F)
            {
                var dids = ExtractDidList(RequestData, sid, sid == 0x22 ? int.MaxValue : 1);
                if (dids.Count > 0)
                    return $"[ {info.Value.Name} ---> {string.Join(", ", dids)} ]";
            }

            return $"[ {info.Value.Name} ]";
        }

        /// <summary>
        /// 标题行第一列：<see cref="ServiceDescription"/> 中箭头左侧的服务名（保留方括号），
        /// 无子功能时即完整描述（如 "[ ECU Reset ]"、"[ Command Sequence ]"、未登记 SID 的 "0xAA"）。
        /// </summary>
        public string ServiceNameDisplay
        {
            get
            {
                string description = ServiceDescription;
                int idx = description.IndexOf(SubFunctionSeparator, StringComparison.Ordinal);
                return idx < 0 ? description : description.Substring(0, idx) + " ]";
            }
        }

        /// <summary>
        /// 标题行第二列：<see cref="ServiceDescription"/> 中箭头右侧的子功能/动作文本，
        /// 前面补齐箭头（如 "---> 扩展会话"、"---> 安全访问0x01请求种子"），无子功能时为空串。
        /// </summary>
        public string SubFunctionDisplay
        {
            get
            {
                string description = ServiceDescription;
                int idx = description.IndexOf(SubFunctionSeparator, StringComparison.Ordinal);
                return idx < 0
                    ? string.Empty
                    : "---> " + description.Substring(idx + SubFunctionSeparator.Length,
                                                      description.Length - idx - SubFunctionSeparator.Length - 2);
            }
        }

        private const string SubFunctionSeparator = " ---> ";

        /// <summary>
        /// 右侧解析面板内容：
        /// 否定响应 → NRC 码与描述；
        /// 0x19 读 DTC 肯定响应 → DTC 总数 + 逐条 DTC（3 字节故障码 + 状态字节 + 描述）；
        /// 0x22 读数据肯定响应 → 长度 + 每 8 字节一行（十六进制 + ASCII）；
        /// 0x23 读内存肯定响应 → 起始地址 + 长度 + 每 8 字节一行（十六进制 + ASCII）；
        /// 其余情况返回空串。
        /// </summary>
        public string ResponseDetailLines
        {
            get
            {
                if (Status == UdsResponseStatus.Negative && NrcCode.HasValue)
                {
                    byte nrc = NrcCode.Value;
                    return $"-->NRC:0x{nrc:X2}\n-->{UdsResponse.GetNrcDescriptionStatic(nrc)}";
                }

                if (!IsPositive || !TryParseSid(Service, out var sid))
                    return string.Empty;

                if (sid == 0x19)
                    return BuildDtcDetailLines();

                if (sid == 0x23)
                    return BuildMemoryReadDetailLines();

                if (sid != 0x22)
                    return string.Empty;

                var payload = ParseHexBytes(ResponsePayload);
                if (payload.Length <= 3)
                    return string.Empty;

                int length = payload.Length - 3; // 去掉 SID 0x62 + DID(2B)
                var sb = new System.Text.StringBuilder(64 + length * 6);
                sb.Append("--->Length: ").Append(length).Append(" Byte");
                for (int i = 0; i < length; i += 8)
                {
                    int count = Math.Min(8, length - i);
                    sb.Append('\n').Append("--->").Append(i.ToString()).Append(": ");

                    var hex = new System.Text.StringBuilder(24);
                    for (int j = 0; j < count; j++)
                    {
                        if (j > 0) hex.Append(' ');
                        hex.Append(payload[3 + i + j].ToString("X2"));
                    }
                    sb.Append(hex.ToString().PadRight(23)).Append(" | ");

                    for (int j = 0; j < count; j++)
                    {
                        byte b = payload[3 + i + j];
                        sb.Append(b >= 0x20 && b <= 0x7E ? (char)b : '.');
                    }
                }
                return sb.ToString();
            }
        }

        /// <summary>
        /// 0x19 读 DTC 肯定响应解析：响应净荷为
        /// <c>59 &lt;子功能&gt; &lt;statusAvailabilityMask&gt; &lt;DTCAndStatusRecord 4B × N&gt;</c>。
        /// 只有 0x02 (reportDTCByStatusMask) / 0x0A (reportSupportedDTCs) 的响应是
        /// DTCAndStatusRecord 列表；0x04 / 0x06 返回的是快照/扩展数据记录
        /// （<c>59 04/06 &lt;DTC 3B&gt; &lt;status&gt; &lt;记录号/数据…&gt;</c>），
        /// 不是每 4 字节一条的 DTC 列表，按 <c>(len-3)/4</c> 统计会把记录数据当成成百上千条 DTC——
        /// 这是 DTC 数量统计错误的来源，故这里只对 0x02 / 0x0A 生成逐条列表；
        /// 0x01 只解析可用状态掩码与 DTC 数量。
        /// 每条格式：<c>$XXXXXX SS ### 描述 ###</c>（DTC 3 字节 + 状态 1 字节）。
        /// 描述取自 <see cref="DtcDescriptionCatalog"/>（数据源为 UDS 配置的 DtcDescriptions 节），
        /// 未收录的故障码仍标记为「未定义的故障码」。
        /// </summary>
        private string BuildDtcDetailLines()
        {
            var payload = ParseHexBytes(ResponsePayload);

            // 59 + 子功能 + statusAvailabilityMask，其后每 4 字节一条 DTC 记录
            if (payload.Length < 3)
                return string.Empty;

            // 子功能可能携带 SPR 位（0x80），统计前先剥离
            byte subFunction = (byte)(payload[1] & 0x7F);

            // 0x01 reportNumberOfDTCByStatusMask：59 01 <availabilityMask> <formatId> <DTCNumber 2B>
            // 响应不含逐条 DTC 记录，只解析状态掩码（请求掩码 + 可用掩码）、格式标识与 DTC 数量
            if (subFunction == 0x01)
            {
                if (payload.Length < 6)
                    return string.Empty;

                byte availabilityMask = payload[2];
                byte formatId = payload[3];
                int dtcNumber = (payload[4] << 8) | payload[5];

                string formatName = formatId switch
                {
                    0x00 => "ISO 14229 (UDS)",
                    0x01 => "ISO 14230 (KWP-2000)",
                    0x02 => "SAE J1939",
                    _ => "未定义"
                };

                return new System.Text.StringBuilder(128)
                    .Append(BuildStatusMaskLine(availabilityMask))
                    .Append('\n').Append("--->DTC Format:").Append(formatName)
                    .Append(" (0x").Append(formatId.ToString("X2")).Append(')')
                    .Append('\n').Append("--->DTC Number:").Append(dtcNumber)
                    .ToString();
            }

            if (subFunction != 0x02 && subFunction != 0x0A)
                return string.Empty;

            // 0x02/0x0A：59 <子功能> <availabilityMask> <DTCAndStatusRecord 4B × N>
            int count = (payload.Length - 3) / 4;
            var sb = new System.Text.StringBuilder(96 + count * 48);
            sb.Append(BuildStatusMaskLine(payload[2]))
              .Append('\n').Append("--->DTC Number:").Append(count);

            for (int i = 0; i < count; i++)
            {
                int offset = 3 + i * 4;
                uint dtcCode = (uint)((payload[offset] << 16) | (payload[offset + 1] << 8) | payload[offset + 2]);
                string description = DtcDescriptionCatalog.Describe(dtcCode);

                sb.Append('\n').Append('$')
                  .Append(payload[offset].ToString("X2"))
                  .Append(payload[offset + 1].ToString("X2"))
                  .Append(payload[offset + 2].ToString("X2"))
                  .Append(' ').Append(payload[offset + 3].ToString("X2"))
                  .Append(" ### ").Append(string.IsNullOrEmpty(description) ? "未定义的故障码" : description).Append(" ###");
            }
            return sb.ToString();
        }

        /// <summary>
        /// 0x23 读内存肯定响应解析：附起始地址 + 长度 + 每 8 字节 HEX/ASCII，
        /// 便于与内存映射/标定数据逐字节比对。
        /// 响应净荷为 <c>63 &lt;memory data…&gt;</c>（ISO 14229-1：无 ALFID/地址回显）。
        /// </summary>
        private string BuildMemoryReadDetailLines()
        {
            var response = ParseHexBytes(ResponsePayload);
            if (response.Length < 2 || response[0] != 0x63)
                return string.Empty;

            int dataLength = response.Length - 1;
            var sb = new System.Text.StringBuilder(96 + dataLength * 6);
            sb.Append("--->Address: ").Append(ExtractMemoryReadAddress()).Append('\n');
            sb.Append("--->Length: ").Append(dataLength).Append(" Byte");

            for (int i = 0; i < dataLength; i += 8)
            {
                int count = Math.Min(8, dataLength - i);
                sb.Append('\n').Append("--->").Append(i.ToString()).Append(": ");

                var hex = new System.Text.StringBuilder(24);
                for (int j = 0; j < count; j++)
                {
                    if (j > 0) hex.Append(' ');
                    hex.Append(response[1 + i + j].ToString("X2"));
                }
                sb.Append(hex.ToString().PadRight(23)).Append(" | ");

                for (int j = 0; j < count; j++)
                {
                    byte b = response[1 + i + j];
                    sb.Append(b >= 0x20 && b <= 0x7E ? (char)b : '.');
                }
            }
            return sb.ToString();
        }

        /// <summary>从 0x23 请求帧流中解析 MemoryAddress（ALFID 低半字节决定地址字节数）。</summary>
        private string ExtractMemoryReadAddress()
        {
            var payload = ExtractRequestPayloadPrefix(ParseHexBytes(RequestData));
            int sidIndex = System.Array.IndexOf(payload, (byte)0x23);
            if (sidIndex < 0 || sidIndex + 2 >= payload.Length)
                return "N/A";

            byte alfid = payload[sidIndex + 1];
            int addressLength = alfid & 0x0F;
            if (addressLength is < 1 or > 4 || sidIndex + 2 + addressLength > payload.Length)
                return "N/A";

            uint address = 0;
            for (int i = 0; i < addressLength; i++)
                address = (address << 8) | payload[sidIndex + 2 + i];

            return $"0x{address:X8}";
        }

        /// <summary>是否存在右侧解析面板内容（供 XAML 显隐绑定）。</summary>
        public bool HasResponseDetail => !string.IsNullOrEmpty(ResponseDetailLines);
        private void RaiseResponseDetailChanged()
        {
            RaisePropertyChanged(nameof(ResponseDetailLines));
            RaisePropertyChanged(nameof(HasResponseDetail));
        }

        /// <summary>解析 SID 文本（"0x22" / "22"），失败返回 false。</summary>
        private static bool TryParseSid(string? service, out byte sid)
        {
            sid = 0;
            if (string.IsNullOrEmpty(service) || service.Length < 3) return false;
            return byte.TryParse(
                service.AsSpan(service.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? 2 : 0),
                System.Globalization.NumberStyles.HexNumber,
                null, out sid);
        }

        /// <summary>把空白分隔的十六进制串解析为字节数组；非法片段跳过。</summary>
        private static byte[] ParseHexBytes(string? hex)
        {
            if (string.IsNullOrWhiteSpace(hex)) return Array.Empty<byte>();
            var parts = hex.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var list = new System.Collections.Generic.List<byte>(parts.Length);
            foreach (var part in parts)
            {
                if (byte.TryParse(part.AsSpan(), System.Globalization.NumberStyles.HexNumber, null, out var b))
                    list.Add(b);
            }
            return list.ToArray();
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

        /// <summary>
        /// 0x19 状态掩码行：同一行展示请求掩码（十六进制）与响应中的可用掩码（8 位二进制），
        /// 便于直接对照 DTCStatusMask 各位；请求报文缺失时请求掩码显示 N/A。
        /// </summary>
        private string BuildStatusMaskLine(byte availabilityMask)
        {
            byte? requestMask = ExtractRequestStatusMask(RequestData, 0x19);
            string requestMaskText = requestMask.HasValue
                ? "0x" + requestMask.Value.ToString("X2")
                : "N/A";
            string availabilityMaskText =
                "0b" + System.Convert.ToString(availabilityMask, 2).PadLeft(8, '0');
            return "--->Status Mask: Request=" + requestMaskText
                 + " | Availability=" + availabilityMaskText;
        }

        /// <summary>
        /// 从请求报文提取 0x19 的状态掩码（子功能之后的 1 字节）；
        /// 长度不足时返回 null，显示为 N/A。
        /// </summary>
        private static byte? ExtractRequestStatusMask(string requestData, byte sid)
        {
            if (string.IsNullOrEmpty(requestData)) return null;

            // 与 DID/RID 提取同口径：先剥离 ISO-TP 分帧头，避免填充字节被当成掩码
            var payload = ExtractRequestPayloadPrefix(ParseHexBytes(requestData));
            int sidIndex = System.Array.IndexOf(payload, sid);
            if (sidIndex < 0 || sidIndex + 2 >= payload.Length) return null;

            return payload[sidIndex + 2];
        }

        /// <summary>
        /// 从请求报文提取 0x31 的例程标识符 RID（子功能之后的 2 字节）；
        /// 长度不足时返回 null，由调用方回退为仅展示子功能。
        /// </summary>
        private static ushort? ExtractRoutineId(string requestData, byte sid)
        {
            if (string.IsNullOrEmpty(requestData)) return null;

            // 与 DID 提取同口径：先剥离 ISO-TP 分帧头，避免 CC/AA 填充被当作 RID
            var payload = ExtractRequestPayloadPrefix(ParseHexBytes(requestData));
            int sidIndex = System.Array.IndexOf(payload, sid);
            if (sidIndex < 0 || sidIndex + 3 >= payload.Length) return null;

            return (ushort)((payload[sidIndex + 2] << 8) | payload[sidIndex + 3]);
        }

        /// <summary>
        /// 从请求报文提取 0x14 的 groupOfDTC（SID 之后的 3 字节）；
        /// 长度不足时返回 null，由调用方回退为仅展示服务名。
        /// </summary>
        private static uint? ExtractGroupOfDtc(string requestData, byte sid)
        {
            if (string.IsNullOrEmpty(requestData)) return null;

            // 与 DID/RID 提取同口径：先剥离 ISO-TP 分帧头，避免填充字节被当作组标识
            var payload = ExtractRequestPayloadPrefix(ParseHexBytes(requestData));
            int sidIndex = System.Array.IndexOf(payload, sid);
            if (sidIndex < 0 || sidIndex + 3 >= payload.Length) return null;

            return ((uint)payload[sidIndex + 1] << 16)
                   | ((uint)payload[sidIndex + 2] << 8)
                   | payload[sidIndex + 3];
        }

        /// <summary>
        /// 参数标识符展示文本：与左侧参数下拉框的 DisplayWithDid 完全一致
        /// （「0x0202 - 名称」，未收录名称时仅「0x0202」）。
        /// </summary>
        private string FormatParameterIdentifier(byte sid, ushort identifier) =>
            ParameterIdentifier.Format(identifier, _nameCatalog.Describe(sid, identifier));

        /// <summary>
        /// 从请求报文十六进制串提取 SID 之后的 DID（每 2 字节一个），格式化为
        /// 「0xF195 - ECUSoftwareVersionNumber」（与 DID 下拉框的 DisplayWithDid 一致）；
        /// 名称取自注入的 <see cref="ParameterNameCatalog"/>，未收录时仅显示十六进制。
        /// <paramref name="maxCount"/> 限制提取个数（0x22 可读多个 DID）。
        /// </summary>
        private System.Collections.Generic.List<string> ExtractDidList(
            string requestData, byte sid, int maxCount)
        {
            var result = new System.Collections.Generic.List<string>();
            if (string.IsNullOrEmpty(requestData)) return result;

            // 日志的请求列是帧流（含 PCI 与 CC/AA 填充），需先剥离 ISO-TP 分帧头，
            // 否则填充字节会被误当成 DID（如 0xCCCC）。
            var payload = ExtractRequestPayloadPrefix(ParseHexBytes(requestData));
            int sidIndex = System.Array.IndexOf(payload, sid);
            if (sidIndex < 0) return result;

            for (int i = sidIndex + 1; i + 1 < payload.Length && result.Count < maxCount; i += 2)
            {
                ushort did = (ushort)((payload[i] << 8) | payload[i + 1]);
                result.Add(FormatParameterIdentifier(sid, did));
            }
            return result;
        }

        /// <summary>
        /// 取请求帧流的净荷前缀：经典单帧按 PCI 低 4 位的长度截断（去掉 CC/AA 填充），
        /// CAN FD 单帧逃逸（<c>00 &lt;len&gt;</c>，净荷 8~62 字节）按第二字节长度截断，
        /// 首帧取分帧头之后的 6 字节（SID + DID 必在其中）；非 ISO-TP 帧流原样返回。
        /// </summary>
        private static byte[] ExtractRequestPayloadPrefix(byte[] frameStream)
        {
            if (frameStream.Length == 0) return frameStream;

            int frameType = frameStream[0] >> 4;
            if (frameType == 0x0)
            {
                // CAN FD 单帧逃逸：首字节 0x00，第二字节为净荷长度（如 00 14 = 20 字节）
                if (frameStream[0] == 0x00 && frameStream.Length >= 2)
                {
                    int end = Math.Min(2 + frameStream[1], frameStream.Length);
                    return frameStream[2..end];
                }
                // 经典单帧：PCI 低 4 位为净荷长度
                int sfEnd = Math.Min(1 + (frameStream[0] & 0x0F), frameStream.Length);
                return frameStream[1..sfEnd];
            }
            if (frameType == 0x1) // 首帧：净荷前 6 字节（SID 与 DID 一定包含在内）
            {
                int end = Math.Min(2 + 6, frameStream.Length);
                return frameStream[2..end];
            }
            return frameStream;
        }
    }

    /// <summary>
    /// 响应报文逐行显示模型：<see cref="Text"/> 为该行等宽文本，
    /// <see cref="IsTx"/> 标识该行所属帧为发送方向（流控帧），XAML 据此使用请求侧前景色；
    /// <see cref="IsResponsePending"/> 标识该行属于 NRC 0x78 中间响应段（非最终响应），
    /// XAML 据此使用独立的中间响应色，与最终响应状态色区分。
    /// </summary>
    public sealed class UdsLogFrameRow
    {
        public string Text { get; set; } = string.Empty;
        public bool IsTx { get; set; }
        public bool IsFlowControl { get; set; }
        public bool IsResponsePending { get; set; }
    }
}
