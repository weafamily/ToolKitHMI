namespace Allinone.Services.Can.Common
{
    /// <summary>CAN 波特率信息</summary>
    public class CanBaudrateInfo
    {
        /// <summary>波特率值（bps，如 500000 表示 500 kbps）</summary>
        public int RealValue { get; }
        /// <summary>显示名称（如 "500K"）</summary>
        public string DisplayName { get; }

        public CanBaudrateInfo(int value, string displayName)
        {
            RealValue = value;
            DisplayName = displayName;
        }

        public override string ToString() => DisplayName;
    }
}
