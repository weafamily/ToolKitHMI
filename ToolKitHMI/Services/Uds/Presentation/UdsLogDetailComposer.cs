using System;
using System.Collections.Generic;
using System.Linq;
using ToolKitHMI.Models.Uds;

namespace ToolKitHMI.Services.Uds.Presentation
{
    /// <summary>
    /// UDS 日志详情条目组合器：按注册顺序执行各策略，聚合非空结果。
    /// </summary>
    public sealed class UdsLogDetailComposer
    {
        private readonly IReadOnlyList<IUdsLogDetailBuilder> _builders;

        /// <summary>按给定顺序注册策略；顺序即输出顺序。</summary>
        public UdsLogDetailComposer(IEnumerable<IUdsLogDetailBuilder> builders)
        {
            _builders = builders?.ToList() ?? throw new ArgumentNullException(nameof(builders));
        }

        /// <summary>按注册顺序执行所有策略，跳过 null 结果，返回聚合条目列表。</summary>
        public IReadOnlyList<LogDetailItem> Build(UdsLogEntry entry)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));

            var items = new List<LogDetailItem>(_builders.Count);
            foreach (var builder in _builders)
            {
                var item = builder.Build(entry);
                if (item != null)
                    items.Add(item);
            }
            return items;
        }

        /// <summary>
        /// 按当前输出顺序注册 9 个默认策略：
        /// Direction → Service → Status → Error → StatusMask → IsoTpFrames → Payload → Dtc → Ascii。
        /// </summary>
        public static UdsLogDetailComposer CreateDefault(UdsErrorPresenterRegistry registry)
        {
            if (registry == null) throw new ArgumentNullException(nameof(registry));

            return new UdsLogDetailComposer(new IUdsLogDetailBuilder[]
            {
                new DirectionDetailBuilder(),
                new ServiceDetailBuilder(),
                new StatusDetailBuilder(),
                new ErrorDetailBuilder(registry),
                new StatusMaskDetailBuilder(),
                new IsoTpFramesDetailBuilder(),
                new PayloadDetailBuilder(),
                new DtcDetailBuilder(),
                new AsciiDetailBuilder()
            });
        }
    }
}
