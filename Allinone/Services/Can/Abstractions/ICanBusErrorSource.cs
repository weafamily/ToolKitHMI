using System;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Abstractions
{
    /// <summary>
    /// 结构化总线错误来源（可选能力）。
    /// <para>
    /// 驱动在丢弃错误帧/状态帧的同时发布 <see cref="BusError"/>，
    /// 上层可据此做诊断日志、错误分类统计或 UI 提示；计数器语义保持不变。
    /// </para>
    /// </summary>
    public interface ICanBusErrorSource
    {
        /// <summary>总线错误/状态事件。</summary>
        event EventHandler<CanBusError>? BusError;
    }
}
