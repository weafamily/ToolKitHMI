using System.Collections.ObjectModel;
using Prism.Mvvm;
using ToolKitHMI.Services.Uds;

namespace ToolKitHMI.Models.Uds
{
    /// <summary>
    /// UDS DID 定义模型，用于页面绑定。
    /// </summary>
    public class UdsDidDefinition : BindableBase
    {
        private string _displayName = string.Empty;
        public string DisplayName { get => _displayName; set => SetProperty(ref _displayName, value); }

        private string _displayValue = string.Empty;
        public string DisplayValue { get => _displayValue; set => SetProperty(ref _displayValue, value); }

        private ushort _dataIdentifier;
        public ushort DataIdentifier { get => _dataIdentifier; set => SetProperty(ref _dataIdentifier, value); }

        private string _didDescription = string.Empty;
        public string DidDescription { get => _didDescription; set => SetProperty(ref _didDescription, value); }

        private int _dataLength;
        public int DataLength { get => _dataLength; set => SetProperty(ref _dataLength, value); }

        private bool _isDefault;
        public bool IsDefault { get => _isDefault; set => SetProperty(ref _isDefault, value); }

        public string DidHex => $"0x{DataIdentifier:X4}";
    }

    /// <summary>
    /// 诊断日志条目，用于页面列表绑定。
    /// </summary>
    public class UdsLogEntry : BindableBase
    {
        private string _timestamp = string.Empty;
        public string Timestamp { get => _timestamp; set => SetProperty(ref _timestamp, value); }

        private string _direction = string.Empty;
        public string Direction { get => _direction; set => SetProperty(ref _direction, value); }

        private string _service = string.Empty;
        public string Service { get => _service; set => SetProperty(ref _service, value); }

        private string _data = string.Empty;
        public string Data { get => _data; set => SetProperty(ref _data, value); }

        private string _response = string.Empty;
        public string Response { get => _response; set => SetProperty(ref _response, value); }

        private string _status = string.Empty;
        public string Status { get => _status; set => SetProperty(ref _status, value); }

        private bool _isPositive;
        public bool IsPositive { get => _isPositive; set => SetProperty(ref _isPositive, value); }
    }
}
