using Prism.Mvvm;
using System.Reflection;

namespace ToolKitHMI.ViewModels
{
    public class MainWindowViewModel : BindableBase
    {
        /// <summary>
        /// 主窗口标题（含版本号）。
        /// 优先读取 AssemblyInformationalVersion（对应 csproj 的 Version 属性，
        /// 由 publish.ps1 在发布时注入，保留原始字符串如 "1.0.1" 或 "1.0.1-beta"），
        /// 避免 AssemblyVersion 渲染成 4 段 "1.0.1.0"。回退到 AssemblyVersion 兜底。
        /// </summary>
        public string Title { get; } = $"ToolKit v{GetVersionString()}";

        private static string GetVersionString()
        {
            var asm = Assembly.GetExecutingAssembly();
            return asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                   ?? asm.GetName().Version?.ToString()
                   ?? "0.0.0";
        }
    }
}
