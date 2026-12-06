using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Uds.Common;
using Allinone.Views;

namespace Allinone.Services.Uds.Confirmation
{
    /// <summary>
    /// 基于 WPF 模态窗口的破坏性操作确认实现。
    /// </summary>
    public sealed class WpfUdsDestructiveActionConfirmation : IUdsDestructiveActionConfirmation
    {
        /// <inheritdoc />
        public bool Confirm(UdsDestructiveActionInfo action)
            => UdsDestructiveActionWindow.Confirm(action);
    }
}
