using System.Collections.Generic;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Dbc;

namespace Allinone.Services.Can.Abstractions
{
    /// <summary>
    /// DBC 解码服务：负责加载数据库并把 CAN 报文解码为信号列表。
    /// <para>
    /// 每个 CanTool 页面持有一个实例（瞬时生命周期）；未加载数据库时 <see cref="Decode"/>
    /// 返回空列表，调用方无需判空。
    /// </para>
    /// </summary>
    public interface IDbcService
    {
        /// <summary>当前已加载的数据库；未加载时为 null。</summary>
        DbcDatabase? Database { get; }

        /// <summary>当前数据库文件路径；未加载时为 null。</summary>
        string? LoadedPath { get; }

        /// <summary>
        /// 加载 DBC 文件。解析失败抛 <see cref="DbcFormatException"/>，IO 失败抛 <see cref="System.IO.IOException"/>。
        /// </summary>
        DbcDatabase Load(string filePath);

        /// <summary>清除已加载的数据库。</summary>
        void Clear();

        /// <summary>解码一条报文；无匹配帧或未加载数据库时返回空列表。</summary>
        IReadOnlyList<DecodedSignal> Decode(CanMessage message);
    }
}
