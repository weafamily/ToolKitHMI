using Prism.Mvvm;

namespace ToolKitHMI.Models
{
    /// <summary>C 头文件中解析出的枚举成员模型</summary>
    public class EnumMemberModel : BindableBase
    {
        private bool _isSelected = true;

        /// <summary>所属枚举类型名称</summary>
        public string EnumTypeName { get; set; } = string.Empty;

        /// <summary>枚举成员名（C 标识符）</summary>
        public string MemberName { get; set; } = string.Empty;

        /// <summary>枚举成员的显式值（若有）</summary>
        public string? ExplicitValue { get; set; }

        /// <summary>在所有成员中的全局索引（用于生成 array[index]）</summary>
        public int GlobalIndex { get; set; }

        /// <summary>是否选中（勾选后才生成对应代码行）</summary>
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        /// <summary>生成的代码行预览</summary>
        public string CodePreview => $"    hwa_setoutput({MemberName}, array[{GlobalIndex}]);";
    }
}
