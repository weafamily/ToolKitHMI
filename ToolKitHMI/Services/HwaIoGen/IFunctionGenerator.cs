using System.Collections.Generic;
using ToolKitHMI.Globals;
using ToolKitHMI.Models;

namespace ToolKitHMI.Services.HwaIoGen
{
    

    /// <summary>
    /// C 函数代码生成器接口 — 每个实现类负责生成一个独立的 C 函数或声明块。
    /// ViewModel 通过遍历 IFunctionGenerator 列表编排生成，不再直接持有 Build 逻辑。
    /// </summary>
    public interface IFunctionGenerator
    {
        /// <summary>生成的 C 函数名（用于日志/调试）</summary>
        string FunctionName { get; }

        /// <summary>判断当前上下文是否需要生成此函数（如对应类别有勾选成员）</summary>
        bool ShouldGenerate(GenerationContext ctx);

        /// <summary>生成函数体 C 代码</summary>
        string Generate(GenerationContext ctx);
    }
}
