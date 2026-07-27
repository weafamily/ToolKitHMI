using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ToolKitHMI.Models.Uds
{
    /// <summary>
    /// UDS DID 定义模型，用于页面绑定
    /// </summary>
    public class UdsDidDefinition: BindableBase
    {
        private ushort _dataIdentifier;
        public ushort DataIdentifier { get => _dataIdentifier; set => SetProperty(ref _dataIdentifier, value); }

        private string _didDescription = string.Empty;
        public string DidDescription { get => _didDescription; set => SetProperty(ref _didDescription, value); }

        private bool _isDefault;
        public bool IsDefault { get => _isDefault; set => SetProperty(ref _isDefault, value); }

        private string _defaultValue = string.Empty;
        public string DefaultValue { get => _defaultValue; set => SetProperty(ref _defaultValue, value); }

        public string DidHex => $"0x{DataIdentifier:X4}";

        /// <summary>ComboBox 显示文本：名称 + DID 标识符</summary>
        public string DisplayWithDid =>
            string.IsNullOrEmpty(DidDescription) ? DidHex : $"{DidDescription} ({DidHex})";
    }
}
