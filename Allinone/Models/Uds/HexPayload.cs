using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Allinone.Models.Uds
{
    /// <summary>
    /// UDS 数据载荷值对象：HEX 文本到字节序列的<b>严格</b>解析结果。
    /// <para>
    /// 设计契约（M-1）：解析不做任何静默补偿——任一 token 非法即整体判定为非法
    /// （<see cref="IsValid"/> 为 false 且 <see cref="InvalidTokens"/> 非空），
    /// 绝不把非法输入悄悄替换为 0x00 后照常发送。调用方必须显式处理非法状态
    /// （发送前阻断 + UI 内联提示 + 诊断日志），避免"输入/配置出错但报文照发"的静默失败。
    /// </para>
    /// </summary>
    public sealed class HexPayload
    {
        private static readonly HexPayload s_Empty = new(Array.Empty<byte>(), Array.Empty<HexParseError>());

        /// <summary>token 分隔符（空格/制表符/换行）；置于静态字段避免每次解析重复分配。</summary>
        private static readonly char[] TokenSeparators = { ' ', '\t', '\n', '\r' };

        /// <summary>空载荷（无字节、无错误）：空串/全空白输入的结果，恒为合法。</summary>
        public static HexPayload Empty => s_Empty;

        /// <summary>私有构造：仅经 <see cref="Parse"/> 产出，保证"字节序列 + 错误明细"始终成对且互不矛盾。</summary>
        private HexPayload(byte[] bytes, IReadOnlyList<HexParseError> invalidTokens)
        {
            Bytes = bytes;
            InvalidTokens = invalidTokens;
        }

        /// <summary>
        /// 解析得到的字节序列。非法 token 对应位置以 0x00 占位（仅为便于呈现字节位），
        /// <see cref="IsValid"/> 为 false 时该序列<b>不得</b>用于发送。
        /// </summary>
        public IReadOnlyList<byte> Bytes { get; }

        /// <summary>非法 token 明细（按出现顺序）；为空表示全部 token 合法。</summary>
        public IReadOnlyList<HexParseError> InvalidTokens { get; }

        /// <summary>true = 全部 token 合法（空载荷亦为 true）。</summary>
        public bool IsValid => InvalidTokens.Count == 0;

        /// <summary>
        /// 严格解析 HEX 文本：以空格/制表符/换行分隔，每个 token 视为一个字节。
        /// </summary>
        /// <param name="text">HEX 文本（可为 null / 空 / 全空白）</param>
        /// <returns>解析结果；非法 token 记入 <see cref="InvalidTokens"/>，本方法不抛异常</returns>
        public static HexPayload Parse(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return Empty;

            var parts = SplitTokens(text);
            var bytes = new byte[parts.Length];
            List<HexParseError>? errors = null;

            for (int i = 0; i < parts.Length; i++)
            {
                if (byte.TryParse(parts[i], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
                {
                    bytes[i] = b;
                }
                else
                {
                    // 迟分配：合法输入零额外分配（解析位于 UI 属性变化链路）
                    errors ??= new List<HexParseError>();
                    errors.Add(new HexParseError(i, parts[i]));
                }
            }

            return errors == null
                ? new HexPayload(bytes, Array.Empty<HexParseError>())
                : new HexPayload(bytes, errors);
        }

        /// <summary>
        /// 规范化 HEX 文本为统一的显示形式：逐 token 去掉 <c>0x</c>/<c>0X</c> 前缀，可解析者为大写两位。
        /// <para>
        /// 目的：外部/内嵌 JSON 预设常按 UDS 报文惯例书写为 <c>0x1F 0x2E</c>，而界面净荷框只接受纯 hex
        /// 字符与空格（见 <c>HexByteInputBehavior</c>），带前缀会被逐字符过滤而导致字节错位
        /// （<c>0x1F</c> → <c>01 F</c>）。故在载入 UI 前统一归一化：显示格式一致，且字节语义不变。
        /// </para>
        /// 无法解析的 token 原样保留，以便后续仍被判定为非法（不掩盖配置错误）。
        /// </summary>
        /// <param name="text">原始 HEX 文本（可为 null / 空 / 全空白）</param>
        /// <returns>规范化文本（空或全空白输入返回空串）</returns>
        public static string Normalize(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;

            var parts = SplitTokens(text);
            var builder = new StringBuilder(parts.Length * 3);
            for (int i = 0; i < parts.Length; i++)
            {
                if (i > 0) builder.Append(' ');
                builder.Append(NormalizeToken(parts[i]));
            }
            return builder.ToString();
        }

        /// <summary>按统一分隔符切分 token。</summary>
        private static string[] SplitTokens(string text) =>
            text.Split(TokenSeparators, StringSplitOptions.RemoveEmptyEntries);

        /// <summary>归一化单个 token：去 <c>0x</c> 前缀；可解析为字节则输出大写两位，否则原样返回。</summary>
        private static string NormalizeToken(string token)
        {
            var body = token.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? token.Substring(2) : token;
            return byte.TryParse(body, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)
                ? value.ToString("X2", CultureInfo.InvariantCulture)
                : token;
        }
    }
}