using System.Collections.ObjectModel;
using Prism.Mvvm;
using ToolKitHMI.Services.Uds;
using ToolKitHMI.Services.Uds.Core;

namespace ToolKitHMI.Models.Uds
{
    /// <summary>
    /// 诊断日志条目，用于页面列表绑定
    /// </summary>
    public class UdsLogEntry : BindableBase
    {
        private string _timestamp = string.Empty;
        public string Timestamp { get => _timestamp; set => SetProperty(ref _timestamp, value); }

        /// <summary>
        /// 时间显示（去毫秒）：按毫秒分隔符 '.' 截断——原实现假定固定 12 字符格式
        /// （"HH:mm:ss.fff"）Substring(0,8)，格式变更即错位（P2-19）。
        /// </summary>
        public string TimeDisplay
        {
            get
            {
                if (string.IsNullOrEmpty(_timestamp)) return string.Empty;
                int dotIdx = _timestamp.IndexOf('.');
                return dotIdx > 0 ? _timestamp.Substring(0, dotIdx) : _timestamp;
            }
        }

        private string _direction = string.Empty;
        public string Direction { get => _direction; set => SetProperty(ref _direction, value); }

        public string CanIdDisplay
        {
            get
            {
                if (string.IsNullOrEmpty(_direction)) return string.Empty;
                return System.Text.RegularExpressions.Regex.Replace(_direction, @"\(dlc=[^)]+\)", string.Empty);
            }
        }

        private string _service = string.Empty;
        public string Service { get => _service; set => SetProperty(ref _service, value); }

        private string _requestData = string.Empty;
        public string RequestData { get => _requestData; set => SetProperty(ref _requestData, value); }

        private string _responseData = string.Empty;
        public string ResponseData { get => _responseData; set => SetProperty(ref _responseData, value); }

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
        public bool IsPositive { get => _isPositive; set => SetProperty(ref _isPositive, value); }

        private IReadOnlyList<IsoTpFrameLog> _frameLogs = Array.Empty<IsoTpFrameLog>();
        public IReadOnlyList<IsoTpFrameLog> FrameLogs
        {
            get => _frameLogs;
            set => SetProperty(ref _frameLogs, value);
        }

        public string FrameLogsDisplay
        {
            get
            {
                if (_frameLogs == null || _frameLogs.Count == 0)
                    return string.Empty;
                var sb = new System.Text.StringBuilder();
                foreach (var log in _frameLogs)
                {
                    if (sb.Length > 0)
                        sb.AppendLine();
                    sb.Append(log.FrameSummary);
                }
                return sb.ToString();
            }
        }

        /// <summary>状态列显示文本（二态：正响应 Positive，其余一律 Negative）。</summary>
        public string StatusDisplay => IsPositive ? "Positive" : "Negative";
    }
}
