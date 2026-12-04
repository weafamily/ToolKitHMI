using System.Collections.Generic;
using Allinone.Models;
using Allinone.Models.Hwa;

namespace Allinone.Services.HwaIoGen
{
    /// <summary>
    /// HWA IO 文件解析结果 — 不可变快照，承载 <see cref="IHwaCodeGenService.AsyncParse"/> 的全部产物。
    /// ViewModel 据此填充 ObservableCollection 与生成上下文。
    /// </summary>
    public sealed class HwaParseResult
    {
        /// <summary>解析出的全部枚举成员（按文件顺序、含未勾选成员，保留 GlobalIndex 位序）</summary>
        public IReadOnlyList<EnumMemberModel> Members { get; init; }
            = new List<EnumMemberModel>();

        /// <summary>Output 成员名 → DoutConfigModel 快速索引（OutputIndex 去重，首次出现为准）</summary>
        public IReadOnlyDictionary<string, DoutConfigModel> DoutConfigByName { get; init; }
            = new Dictionary<string, DoutConfigModel>();

        /// <summary>成功解析的文件数（用于状态提示）</summary>
        public int ParsedFileCount { get; init; }

        /// <summary>解析失败的文件错误清单（文件名 + 异常消息），无错误时为空列表</summary>
        public IReadOnlyList<string> Errors { get; init; }
            = new List<string>();

        /// <summary>是否解析到至少一个成员</summary>
        public bool HasMembers => Members.Count > 0;
    }
}
