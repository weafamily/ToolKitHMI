using System;
using System.Collections.Generic;
using Allinone.Services.Uds.Abstractions;

namespace Allinone.Services.Uds.Core
{
    /// <summary>ISO-TP 事务结果（响应数据 + 帧日志）</summary>
    public class IsoTpTransactionResult
    {
        public byte[] ResponseData { get; init; } = Array.Empty<byte>();
        public IReadOnlyList<IsoTpFrameLog> FrameLogs { get; init; } = Array.Empty<IsoTpFrameLog>();
    }
}
