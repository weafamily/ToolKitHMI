using System;
using Prism.Mvvm;
using Allinone.Services.Can.Common;

namespace Allinone.Models.Can
{
    /// <summary>CAN 报文数据模型</summary>
    public class CanMessageModel : BindableBase
    {
        private string _timestamp = string.Empty;
        private uint _count;
        private string _identifier = string.Empty;
        private int _channel;
        private CanDirectionType _direction;
        private int _length;
        private string _rawData = string.Empty;
        private string _decodedSignals = string.Empty;
        private string _countdown = string.Empty;
        private string _mergeKey = string.Empty;
        private string _frameFormatDisplay = string.Empty;
        private CanIdFormat _idFormat;
        private string _brsDisplay = "";
        private DateTime _lastUpdated = DateTime.Now;

        public string Timestamp { get => _timestamp; set => SetProperty(ref _timestamp, value); }
        public uint Count { get => _count; set => SetProperty(ref _count, value); }
        public string Identifier { get => _identifier; set => SetProperty(ref _identifier, value); }
        public int Channel { get => _channel; set => SetProperty(ref _channel, value); }
        public CanDirectionType Direction { get => _direction; set => SetProperty(ref _direction, value); }

        /// <summary>协议格式显示：CAN / CANFD</summary>
        public string FrameFormatDisplay { get => _frameFormatDisplay; set => SetProperty(ref _frameFormatDisplay, value); }

        /// <summary>标识符位宽：标准（11 位）/ 扩展（29 位），显示文本由 EnumDescriptionConverter 输出</summary>
        public CanIdFormat IdFormat { get => _idFormat; set => SetProperty(ref _idFormat, value); }

        public int Length { get => _length; set => SetProperty(ref _length, value); }
        public string RawData { get => _rawData; set => SetProperty(ref _rawData, value); }

        /// <summary>DBC 解码后的信号文本（未加载 DBC 或该帧无定义时为空）。</summary>
        public string DecodedSignals { get => _decodedSignals; set => SetProperty(ref _decodedSignals, value); }

        public string Countdown { get => _countdown; set => SetProperty(ref _countdown, value); }
        public string MergeKey { get => _mergeKey; set => SetProperty(ref _mergeKey, value); }
        public string BrsDisplay { get => _brsDisplay; set => SetProperty(ref _brsDisplay, value); }
        /// <summary>最后一次更新时间，用于超时清除（15 分钟内未更新则移除）</summary>
        public DateTime LastUpdated { get => _lastUpdated; set => SetProperty(ref _lastUpdated, value); }
    }
}
