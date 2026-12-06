using Allinone.Services.Uds.Common;

namespace Allinone.Services.Uds.Abstractions
{
    /// <summary>
    /// 破坏性 UDS 操作的用户确认服务。
    /// UI 层实现负责展示确认窗口；测试可注入返回固定结果的替身。
    /// </summary>
    public interface IUdsDestructiveActionConfirmation
    {
        /// <summary>
        /// 请求用户确认破坏性操作。
        /// </summary>
        /// <param name="action">待确认操作的风险信息</param>
        /// <returns>true 表示用户明确确认执行；false 表示取消。</returns>
        bool Confirm(UdsDestructiveActionInfo action);
    }
}
