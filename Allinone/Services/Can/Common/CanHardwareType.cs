namespace Allinone.Services.Can.Common
{
    /// <summary>支持的 CAN 硬件类型</summary>
    public enum CanHardwareType
    {
        /// <summary>Kvaser</summary>
        KVASER,
        /// <summary>同星/TOSUN</summary>
        TOSUN,

        /// <summary>
        /// 虚拟驱动（进程内虚拟总线，无硬件）。
        /// 仅开发开关开启时注册并出现在驱动下拉框，Release 默认不可见；
        /// 不要用于生产环境的真实收发。
        /// </summary>
        VIRTUAL
    }
}
