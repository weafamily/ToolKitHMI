using System;

namespace Allinone.Models.Uds
{
    /// <summary>
    /// HEX 载荷解析错误明细（值对象）。
    /// 记录非法 token 及其在载荷中的字节位序号，用于发送前阻断时向用户显式指出出错位置，
    /// 替代原先"静默置 0x00 后照常发送"的隐式失败。
    /// </summary>
    public readonly struct HexParseError
    {
        /// <summary>构造解析错误明细。</summary>
        /// <param name="position">非法 token 的字节位序号（按分隔符切分后的下标，从 0 起）</param>
        /// <param name="token">非法 token 原文（null 归一为空串）</param>
        public HexParseError(int position, string? token)
        {
            Position = position;
            Token = token ?? string.Empty;
        }

        /// <summary>非法 token 的字节位序号（从 0 起）。</summary>
        public int Position { get; }

        /// <summary>非法 token 原文。</summary>
        public string Token { get; }

        /// <summary>格式化为面向用户的中文描述，如 <c>第2字节:'ZZ'</c>（序号从 1 起，便于与界面字节位对齐）。</summary>
        public override string ToString() => $"第{Position + 1}字节:'{Token}'";
    }
}