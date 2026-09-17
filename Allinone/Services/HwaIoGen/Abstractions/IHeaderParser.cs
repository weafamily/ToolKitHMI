using System.Collections.Generic;
using Allinone.Models;
using Allinone.Models.Hwa;

namespace Allinone.Services.HwaIoGen
{
    /// <summary>
    /// C 头文件解析器接口 — 负责从 .h 源码中提取 enum 枚举成员，
    /// 以及根据文件名推断目标枚举与分类。
    /// 从 ViewModel 中抽出的 Parser 层，使 ViewModel 只关注 UI 绑定与代码生成。
    /// </summary>
    public interface IHeaderParser
    {
        /// <summary>
        /// 从 C 头文件源码中提取指定名称的 enum 块，返回其成员列表。
        /// 当 <paramref name="targetEnumName"/> 非空时，仅解析 typedef 别名或 tag
        /// 与之匹配的枚举（如 INPUTS_ENUM），其余枚举忽略。
        /// 支持 typedef enum / enum tag / 匿名 enum、显式值、注释剥除、条件编译处理。
        /// 可传入 <paramref name="macroContext"/>，在解析前对源做宏展开预处理
        /// （还原 X-Macro 对象宏/函数宏 token，如 SLAVE1_DIGITAL_INPUT_TABLE）。
        /// </summary>
        List<EnumMemberModel> ParseEnums(string source, string targetEnumName, MemberCategory category, int startIndex, HeaderMacroTable? macroContext = null);

        /// <summary>
        /// 根据文件名推断该文件需解析的目标枚举与分类列表。
        ///   *input*  → INPUTS_ENUM/Input + AN_MCU_ENUM/AdcMcu + AN_MUX_ENUM/AdcMux
        ///   *output* → OUTPUTS_ENUM/Output
        ///   其它     → 空串/Legacy
        /// </summary>
        List<(string target, MemberCategory category)> InferTargetsAndCategories(string fileName);

        /// <summary>向后兼容：取首个目标用于 TargetEnumName 显示参考。</summary>
        (string target, MemberCategory category)? InferTargetAndCategory(string fileName);
    }
}
