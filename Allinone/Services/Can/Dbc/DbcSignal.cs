using System;
using System.Collections.Generic;
using System.Globalization;

namespace Allinone.Services.Can.Dbc
{
    /// <summary>DBC 信号物理值类型（决定原始位的解释方式）。</summary>
    public enum DbcSignalValueType
    {
        /// <summary>整数（默认，按有符号/无符号解释）。</summary>
        Integer = 0,

        /// <summary>IEEE 754 单精度浮点（SIG_VALTYPE_ = 1）。</summary>
        Float = 1,

        /// <summary>IEEE 754 双精度浮点（SIG_VALTYPE_ = 2）。</summary>
        Double = 2,
    }

    /// <summary>DBC <c>SG_MUL_VAL_</c> 声明的多路复用取值范围（闭区间）。</summary>
    public readonly record struct DbcValueRange(long Min, long Max)
    {
        /// <summary>值是否落在范围内（Min &gt; Max 视为无效范围）。</summary>
        public bool Contains(long value) => Min <= Max && value >= Min && value <= Max;
    }

    /// <summary>
    /// DBC 信号定义（不可变）。
    /// <para>
    /// 负责把一帧原始字节按 DBC 的起始位/长度/字节序/符号/缩放提取为物理值；
    /// 不负责帧查找与多路复用判定，那部分由 <see cref="DbcFrame"/> 统一调度。
    /// </para>
    /// </summary>
    public sealed class DbcSignal
    {
        /// <summary>信号名（DBC 标识符）。</summary>
        public string Name { get; }

        /// <summary>起始位（DBC 位编号：Intel 为 LSB，Motorola 为 MSB）。</summary>
        public int StartBit { get; }

        /// <summary>位长度（1~64）。</summary>
        public int Length { get; }

        /// <summary>是否小端（Intel，DBC 的 @1）。</summary>
        public bool IsLittleEndian { get; }

        /// <summary>是否有符号（DBC 的 -）。</summary>
        public bool IsSigned { get; }

        /// <summary>缩放因子（物理值 = 原始值 * Factor + Offset）。</summary>
        public double Factor { get; }

        /// <summary>偏移量。</summary>
        public double Offset { get; }

        /// <summary>DBC 声明的最小值（仅展示/校验用）。</summary>
        public double Minimum { get; }

        /// <summary>DBC 声明的最大值（仅展示/校验用）。</summary>
        public double Maximum { get; }

        /// <summary>物理单位（可为空）。</summary>
        public string Unit { get; }

        /// <summary>接收节点列表（原始文本）。</summary>
        public string Receivers { get; }

        /// <summary>是否为多路复用选择器（DBC 的 M）。</summary>
        public bool IsMultiplexer { get; }

        /// <summary>
        /// 所属多路复用值（DBC 的 mX）；为 null 表示非多路复用信号。
        /// </summary>
        public int? MultiplexerValue { get; }

        /// <summary>物理值类型（整数/浮点/双精度）。</summary>
        public DbcSignalValueType ValueType { get; }

        /// <summary>值表（VAL_）：原始值 → 文本。</summary>
        public IReadOnlyDictionary<long, string> ValueTable { get; }

        /// <summary>信号注释（CM_ SG_），无注释时为 null。</summary>
        public string? Comment { get; }

        /// <summary>信号属性（BA_ "属性名" SG_ ...）：属性名 → 原始值文本。</summary>
        public IReadOnlyDictionary<string, string> Attributes { get; }

        /// <summary>
        /// 扩展多路复用（SG_MUL_VAL_）引用的选择器信号名；为 null 表示未声明扩展复用。
        /// </summary>
        public string? MultiplexerSignalName { get; }

        /// <summary>
        /// 扩展多路复用取值范围：仅当 <see cref="MultiplexerSignalName"/> 的原始值落在范围内时，
        /// 本信号才有效。未声明 SG_MUL_VAL_ 时为空。
        /// </summary>
        public IReadOnlyList<DbcValueRange> MultiplexerRanges { get; }

        /// <summary>是否声明了扩展多路复用（SG_MUL_VAL_）。</summary>
        public bool HasExtendedMultiplexing
            => !string.IsNullOrEmpty(MultiplexerSignalName) && MultiplexerRanges.Count > 0;

        private static readonly IReadOnlyDictionary<string, string> EmptyAttributes =
            new Dictionary<string, string>(0);

        private static readonly IReadOnlyList<DbcValueRange> EmptyRanges = Array.Empty<DbcValueRange>();

        /// <summary>创建信号定义。</summary>
        public DbcSignal(
            string name,
            int startBit,
            int length,
            bool isLittleEndian,
            bool isSigned,
            double factor,
            double offset,
            double minimum,
            double maximum,
            string unit,
            string receivers,
            bool isMultiplexer,
            int? multiplexerValue,
            DbcSignalValueType valueType,
            IReadOnlyDictionary<long, string>? valueTable,
            string? comment = null,
            IReadOnlyDictionary<string, string>? attributes = null,
            string? multiplexerSignalName = null,
            IReadOnlyList<DbcValueRange>? multiplexerRanges = null)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("信号名不能为空", nameof(name));
            if (length <= 0 || length > 64)
                throw new ArgumentOutOfRangeException(nameof(length), "信号位长度须在 1~64 之间");
            if (startBit < 0)
                throw new ArgumentOutOfRangeException(nameof(startBit), "起始位不能为负");

            Name = name;
            StartBit = startBit;
            Length = length;
            IsLittleEndian = isLittleEndian;
            IsSigned = isSigned;
            Factor = factor;
            Offset = offset;
            Minimum = minimum;
            Maximum = maximum;
            Unit = unit ?? string.Empty;
            Receivers = receivers ?? string.Empty;
            IsMultiplexer = isMultiplexer;
            MultiplexerValue = multiplexerValue;
            ValueType = valueType;
            ValueTable = valueTable ?? new Dictionary<long, string>(0);
            Comment = string.IsNullOrEmpty(comment) ? null : comment;
            Attributes = attributes ?? EmptyAttributes;
            MultiplexerSignalName = string.IsNullOrEmpty(multiplexerSignalName) ? null : multiplexerSignalName;
            MultiplexerRanges = multiplexerRanges ?? EmptyRanges;
        }

        /// <summary>
        /// 从数据段提取原始值。数据不足（信号跨越未收到的字节）时返回 false。
        /// </summary>
        /// <param name="data">帧数据段</param>
        /// <param name="rawValue">原始数值（浮点信号按位重解释后的值）</param>
        public bool TryDecode(ReadOnlySpan<byte> data, out double rawValue)
        {
            rawValue = 0;
            if (data.Length == 0)
                return false;

            if (!TryExtractBits(data, out ulong rawBits))
                return false;

            rawValue = ValueType switch
            {
                DbcSignalValueType.Float => BitConverter.Int32BitsToSingle(unchecked((int)rawBits)),
                DbcSignalValueType.Double => BitConverter.Int64BitsToDouble(unchecked((long)rawBits)),
                _ => DecodeSignedInteger(rawBits),
            };
            return true;
        }

        /// <summary>
        /// 计算物理值（Factor/Offset）。仅当 <see cref="TryDecode"/> 成功时有意义。
        /// </summary>
        public double ToPhysicalValue(double rawValue) => rawValue * Factor + Offset;

        /// <summary>
        /// 尝试用 VAL_ 值表把原始值翻译为文本。
        /// </summary>
        public bool TryGetValueText(double rawValue, out string text)
        {
            text = string.Empty;
            if (ValueTable.Count == 0)
                return false;

            // 值表只对整数原始值有意义；带小数的浮点值不参与查表
            if (rawValue != Math.Truncate(rawValue) || rawValue < long.MinValue || rawValue > long.MaxValue)
                return false;

            if (!ValueTable.TryGetValue((long)rawValue, out string? found) || string.IsNullOrEmpty(found))
                return false;

            text = found;
            return true;
        }

        /// <summary>
        /// 从 DBC 位布局提取原始位。Intel 从起始位向高位增长；Motorola 按“锯齿”顺序跨字节。
        /// </summary>
        private bool TryExtractBits(ReadOnlySpan<byte> data, out ulong rawBits)
        {
            rawBits = 0;

            if (IsLittleEndian)
            {
                for (int i = 0; i < Length; i++)
                {
                    int absoluteBit = StartBit + i;
                    int byteIndex = absoluteBit >> 3;
                    if (byteIndex >= data.Length)
                        return false;

                    int bitInByte = absoluteBit & 7;
                    rawBits |= (ulong)((data[byteIndex] >> bitInByte) & 1) << i;
                }
                return true;
            }

            // Motorola：起始位是信号的 MSB，每字节内从高位到低位，跨字节时字节索引递增
            int bit = StartBit;
            for (int i = 0; i < Length; i++)
            {
                int byteIndex = bit >> 3;
                if (byteIndex >= data.Length)
                    return false;

                int bitInByte = bit & 7;
                rawBits = (rawBits << 1) | (uint)((data[byteIndex] >> bitInByte) & 1);
                bit = bitInByte == 0 ? bit + 15 : bit - 1;
            }
            return true;
        }

        /// <summary>把无符号原始位按信号长度与符号性解释为数值。</summary>
        private double DecodeSignedInteger(ulong rawBits)
        {
            if (!IsSigned)
                return rawBits;

            if (Length >= 64)
                return unchecked((long)rawBits);

            ulong signBit = 1UL << (Length - 1);
            if ((rawBits & signBit) == 0)
                return rawBits;

            // 符号扩展：高位补 1
            ulong mask = ~0UL << Length;
            return unchecked((long)(rawBits | mask));
        }

        /// <summary>格式化物理值（去掉无意义的尾零，避免 UI 出现 800.000）。</summary>
        public static string FormatNumber(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                return value.ToString(CultureInfo.InvariantCulture);

            double abs = Math.Abs(value);
            string format = abs != 0 && (abs >= 1_000_000_000 || abs < 0.0001) ? "G6" : "0.###";
            return value.ToString(format, CultureInfo.InvariantCulture);
        }
    }
}
