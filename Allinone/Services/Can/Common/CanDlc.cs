using System;

namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// CAN DLC 与数据字节长度的换算（经典 CAN 与 CAN FD）。
    /// <para>
    /// 经典 CAN：DLC 0~8 直接对应 0~8 字节；
    /// CAN FD：DLC 9~15 对应 12/16/20/24/32/48/64 字节。
    /// </para>
    /// <para>
    /// 说明：<see cref="DlcToLength"/> 对超出 15 的输入保持"原值返回"（与原
    /// <c>CanMessageFormatter.DlcToByteLength</c> 行为一致），避免改变既有调用方语义；
    /// 需要严格校验时使用 <see cref="LengthToDlc"/>。
    /// </para>
    /// </summary>
    public static class CanDlc
    {
        /// <summary>DLC 上限（CAN FD 15）。</summary>
        public const int MaxDlc = 15;

        /// <summary>经典 CAN 单帧最大字节数。</summary>
        public const int MaxClassicLength = 8;

        /// <summary>CAN FD 单帧最大字节数。</summary>
        public const int MaxFdLength = 64;

        /// <summary>CAN FD 合法数据长度（升序，对应 DLC 9~15）。</summary>
        private static readonly int[] s_fdLengths = { 12, 16, 20, 24, 32, 48, 64 };

        /// <summary>
        /// DLC → 实际数据字节数。经典 0~8 原值；FD 9~15 查表；其余（含负数、&gt;15）原值返回。
        /// </summary>
        public static int DlcToLength(int dlc)
        {
            if (dlc <= 8)
                return dlc;

            return dlc switch
            {
                9 => 12,
                10 => 16,
                11 => 20,
                12 => 24,
                13 => 32,
                14 => 48,
                15 => 64,
                _ => dlc,
            };
        }

        /// <summary>
        /// 实际数据字节数 → 最小可表示的 DLC。
        /// 经典 CAN 超过 8 字节、FD 超过 64 字节或非 FD 合法长度时抛 <see cref="ArgumentOutOfRangeException"/>。
        /// </summary>
        public static int LengthToDlc(int length, bool isCanFd)
        {
            if (length < 0)
                throw new ArgumentOutOfRangeException(nameof(length), "数据长度不能为负");

            if (length <= MaxClassicLength)
                return length;

            if (!isCanFd)
                throw new ArgumentOutOfRangeException(nameof(length), "经典 CAN 数据长度不得超过 8 字节");

            for (int i = 0; i < s_fdLengths.Length; i++)
            {
                if (length <= s_fdLengths[i])
                    return 9 + i;
            }

            throw new ArgumentOutOfRangeException(nameof(length),
                $"CAN FD 数据长度不得超过 {MaxFdLength} 字节");
        }

        /// <summary>是否为 CAN FD 规范允许的数据长度（0~8 或 12/16/20/24/32/48/64）。</summary>
        public static bool IsValidFdLength(int length)
        {
            if (length < 0 || length > MaxFdLength)
                return false;
            if (length <= MaxClassicLength)
                return true;

            foreach (int valid in s_fdLengths)
            {
                if (length == valid)
                    return true;
            }
            return false;
        }
    }
}
