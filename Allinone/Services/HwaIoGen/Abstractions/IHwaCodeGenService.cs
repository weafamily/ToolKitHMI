using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Models;
using Allinone.Models.Hwa;

namespace Allinone.Services.HwaIoGen
{
    /// <summary>
    /// HWA IO 代码生成服务接口 — 封装从 .h/.c 文件解析枚举成员、
    /// 生成 C 代码与更新成员预览的完整业务流程。
    /// ViewModel 仅负责 UI 状态与命令编排，业务逻辑全部委托本服务。
    /// </summary>
    public interface IHwaCodeGenService
    {
        /// <summary>
        /// 解析 .h 头文件与 .c 源文件，提取枚举成员与输出配置。
        /// 文件 I/O 与正则解析在调用方提供的线程上下文执行（建议 Task.Run）。
        /// </summary>
        /// <param name="headerFiles">.h 头文件路径列表</param>
        /// <param name="cFiles">.c 源文件路径列表（用于补充解析硬编码输出配置）</param>
        /// <param name="cancellationToken">取消令牌（导航离开/新解析取代时取消）</param>
        /// <param name="inputMacroExpandEnabled">是否启用输入（INPUT/ADC）X-Macro 宏展开：true（默认）=解析前用
        /// <c>HeaderMacroTable</c> 展开 <c>INPUTS_ENUM</c>/<c>AN_MCU_ENUM</c>/<c>AN_MUX_ENUM</c> 枚举体引用的
        /// config 宏；false=关闭输入宏展开，回退不展开的原样解析</param>
        /// <param name="outputMacroExpandEnabled">是否启用输出（OUTPUT）OUTPUTS_TABLE 占位展开：true（默认）=
        /// 将枚举中的 <c>OUTPUTS_TABLE</c> 占位还原为真实 <c>SO_XX</c> 成员；false=保留占位不展开。</param>
        /// <returns>解析结果（成员列表、输出配置索引、错误清单）</returns>
        Task<HwaParseResult> ParseAsync(
            IReadOnlyList<string> headerFiles,
            IReadOnlyList<string> cFiles,
            CancellationToken cancellationToken = default,
            bool inputMacroExpandEnabled = true,
            bool outputMacroExpandEnabled = true);

        /// <summary>
        /// 根据成员快照与总线策略生成完整 C 代码。
        /// 遍历内部生成器列表（GlobalDeclarations → InputMonitor → HWA_vTestInput →
        /// OutputMonitor → HWA_vTestOutput → RxCallout → AdcMonitor），
        /// 每个 IFunctionGenerator 自行判断是否生成。
        /// </summary>
        /// <param name="allMembers">全部成员快照（含未勾选，保留位序）</param>
        /// <param name="doutConfigByName">Output 成员名 → DoutConfigModel 索引</param>
        /// <param name="bus">总线策略（CAN / CANFD）</param>
        /// <param name="sourceName">源文件名（写入生成代码头部注释）</param>
        /// <returns>生成的 C 代码文本</returns>
        string Generate(
            IReadOnlyList<EnumMemberModel> allMembers,
            IReadOnlyDictionary<string, DoutConfigModel> doutConfigByName,
            IBusStrategy bus,
            string sourceName);

        /// <summary>
        /// 根据成员快照与总线策略生成完整 C 代码（可指定 CAN ID 配置）。
        /// </summary>
        /// <param name="allMembers">全部成员快照（含未勾选，保留位序）</param>
        /// <param name="doutConfigByName">Output 成员名 → DoutConfigModel 索引</param>
        /// <param name="bus">总线策略（CAN / CANFD）</param>
        /// <param name="sourceName">源文件名（写入生成代码头部注释）</param>
        /// <param name="canIdConfig">CAN ID 配置（3 个基址 + 帧序号方向）；null 时回退硬编码默认</param>
        /// <returns>生成的 C 代码文本</returns>
        string Generate(
            IReadOnlyList<EnumMemberModel> allMembers,
            IReadOnlyDictionary<string, DoutConfigModel> doutConfigByName,
            IBusStrategy bus,
            string sourceName,
            HwaCanIdConfig? canIdConfig);

        /// <summary>
        /// 更新各成员的 <see cref="EnumMemberModel.CodePreview"/> 属性。
        /// 解析完成或总线模式切换后调用，使 UI 预览与最终生成代码一致。
        /// Input/Output 成员按字节块对齐 &lt;&lt;；AdcMcu 每成员 1 槽；AdcMux 每成员 8 槽。
        /// </summary>
        /// <param name="members">全部成员（方法就地修改 CodePreview 属性）</param>
        /// <param name="bus">总线策略（决定帧长：CAN=8 / CANFD=64）</param>
        void UpdateCodePreviews(IReadOnlyList<EnumMemberModel> members, IBusStrategy bus);
    }
}
