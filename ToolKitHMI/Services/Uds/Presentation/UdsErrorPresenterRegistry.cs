using ToolKitHMI.Models.Uds;

namespace ToolKitHMI.Services.Uds.Presentation
{
    /// <summary>
    /// 状态 → 错误信息策略的注册表，按 <see cref="UdsResponseStatus"/> 分发。
    /// 默认构造注册全部内置策略；集合构造用于测试与扩展。
    /// </summary>
    public sealed class UdsErrorPresenterRegistry
    {
        private readonly IReadOnlyDictionary<UdsResponseStatus, IUdsErrorPresenter> _presenters;

        /// <summary>
        /// 默认构造：注册全部内置策略。
        /// 仅保留无参构造，避免 Unity 容器按"参数最多构造函数优先"策略
        /// 误选带 <see cref="IEnumerable{T}"/> 参数的构造函数导致集合注入为空。
        /// </summary>
        public UdsErrorPresenterRegistry()
        {
            _presenters = new IUdsErrorPresenter[]
            {
                new PositiveStatusPresenter(),
                new NegativeStatusPresenter(),
                new TimeoutStatusPresenter(),
                new ValidationStatusPresenter(),
                new FailStatusPresenter(),
                new ErrorStatusPresenter(),
                new ExceptionStatusPresenter(),
                new CanNotConnectedStatusPresenter()
            }.ToDictionary(p => p.Status);
        }

        /// <summary>生成错误信息；未命中或无错误时返回 null。</summary>
        public string? BuildErrorMessage(UdsLogEntry entry)
            => _presenters.TryGetValue(entry.Status, out var presenter) ? presenter.BuildErrorMessage(entry) : null;
    }
}
