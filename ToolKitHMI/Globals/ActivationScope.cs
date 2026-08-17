namespace ToolKitHMI.Globals
{
    /// <summary>
    /// 页面激活会话（P0-12 修复）：封装"当前激活代际"状态机。
    /// <para>
    /// 背景：异步页面初始化（如 OnNavigatedTo 中 await 加载配置）期间用户可能已导航离开，
    /// 若加载完成后无条件注册观察者，会注册到已销毁的 ViewModel 且永不注销。
    /// 本组件把"是否仍处于当前激活会话"封装为带句柄的状态机：
    /// 1. <see cref="Enter"/> 返回不可变句柄（捕获当前代际）；
    /// 2. <see cref="ActivationHandle.IsCurrent"/> 是唯一校验点——句柄仍属于最新激活会话才为 true；
    /// 3. <see cref="Leave"/>（导航离开/销毁）使所有在途句柄失效。
    /// 与 <see cref="AsyncExecutionGate.GateHandle"/> 同构（RAII 句柄 + 单一校验点）。
    /// </summary>
    public sealed class ActivationScope
    {
        private int _generation;
        private bool _active;

        /// <summary>当前是否有激活会话。</summary>
        public bool IsActive => _active;

        /// <summary>
        /// 进入激活会话，返回本次会话的句柄。
        /// 异步初始化完成后应通过句柄的 <see cref="ActivationHandle.IsCurrent"/> 校验再执行副作用操作。
        /// </summary>
        public ActivationHandle Enter()
        {
            _active = true;
            return new ActivationHandle(this, ++_generation);
        }

        /// <summary>
        /// 离开激活会话（导航离开 / 销毁时调用）：使所有在途句柄失效。
        /// 幂等：可重复调用。
        /// </summary>
        public void Leave()
        {
            _active = false;
            ++_generation;
        }

        /// <summary>
        /// 激活会话句柄（不可变值类型）。
        /// <see cref="IsCurrent"/>：句柄所属会话仍是当前激活会话时返回 true。
        /// </summary>
        public readonly struct ActivationHandle
        {
            private readonly ActivationScope _scope;
            private readonly int _generation;

            internal ActivationHandle(ActivationScope scope, int generation)
            {
                _scope = scope;
                _generation = generation;
            }

            /// <summary>是否仍是当前激活会话（唯一校验点：激活中 且 代际未被取代）。</summary>
            public bool IsCurrent => _scope._active && _generation == _scope._generation;
        }
    }
}
