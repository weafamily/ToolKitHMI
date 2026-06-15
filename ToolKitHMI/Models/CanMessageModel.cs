using System;
using System.Collections.ObjectModel;
using Prism.Mvvm;
using ToolKitHMI.Services.Can.Common;

namespace ToolKitHMI.Models
{
    /// <summary>CAN 报文数据模型</summary>
    public class CanMessageModel : BindableBase
    {
        private string _timestamp = string.Empty;
        private uint _count;
        private string _identifier = string.Empty;
        private int _channel;
        private CanDirectionType _direction;
        private CanFrameType _frameType;
        private int _length;
        private string _rawData = string.Empty;
        private string _countdown = string.Empty;
        private string _mergeKey = string.Empty;
        private string _frameTypeDisplay = string.Empty;
        private string _brsDisplay = "";
        private double _frameRate;
        private DateTime _lastUpdated = DateTime.Now;

        public string Timestamp { get => _timestamp; set => SetProperty(ref _timestamp, value); }
        public uint Count { get => _count; set => SetProperty(ref _count, value); }
        public string Identifier { get => _identifier; set => SetProperty(ref _identifier, value); }
        public int Channel { get => _channel; set => SetProperty(ref _channel, value); }
        public CanDirectionType Direction { get => _direction; set => SetProperty(ref _direction, value); }
        public CanFrameType FrameType { get => _frameType; set => SetProperty(ref _frameType, value); }
        public int Length { get => _length; set => SetProperty(ref _length, value); }
        public string RawData { get => _rawData; set => SetProperty(ref _rawData, value); }
        public string Countdown { get => _countdown; set => SetProperty(ref _countdown, value); }
        public string MergeKey { get => _mergeKey; set => SetProperty(ref _mergeKey, value); }
        public string FrameTypeDisplay { get => _frameTypeDisplay; set => SetProperty(ref _frameTypeDisplay, value); }
        public string BrsDisplay { get => _brsDisplay; set => SetProperty(ref _brsDisplay, value); }
        public double FrameRate { get => _frameRate; set => SetProperty(ref _frameRate, value); }
        /// <summary>最后一次更新时间，用于超时清除（1 分钟内未更新则移除）</summary>
        public DateTime LastUpdated { get => _lastUpdated; set => SetProperty(ref _lastUpdated, value); }
    }
}
