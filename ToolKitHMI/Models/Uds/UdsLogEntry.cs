using System.Collections.ObjectModel;
using Prism.Mvvm;
using ToolKitHMI.Services.Uds;

namespace ToolKitHMI.Models.Uds
{
    /// <summary>
    /// 诊断日志条目，用于页面列表绑定
    /// </summary>
    public class UdsLogEntry : BindableBase
    {
        private string _timestamp = string.Empty;
        public string Timestamp { get => _timestamp; set => SetProperty(ref _timestamp, value); }

        public string TimeDisplay
        {
            get
            {
                if (string.IsNullOrEmpty(_timestamp)) return string.Empty;
                if (_timestamp.Length >= 12) return _timestamp.Substring(0, 8);
                return _timestamp;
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

        /// <summary>UI 显示用的状态文本 (枚举中文 + NRC/详情)</summary>
        public string StatusDisplay
        {
            get
            {
                switch (Status)
                {
                    case UdsResponseStatus.Positive: return "正响应";
                    case UdsResponseStatus.Negative: return NrcCode.HasValue ? $"NRC 0x{NrcCode.Value:X2}" : "负响应";
                    case UdsResponseStatus.Timeout: return "超时";
                    case UdsResponseStatus.Validation: return string.IsNullOrEmpty(StatusDetail) ? "校验错误" : StatusDetail;
                    case UdsResponseStatus.Fail: return "失败";
                    case UdsResponseStatus.Error: return "错误";
                    case UdsResponseStatus.Exception: return "异常";
                    case UdsResponseStatus.CanNotConnected: return "CAN 未连接";
                    default: return Status.ToString();
                }
            }
        }
    }
}
