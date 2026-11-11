namespace Allinone.Services.HwaIoGen
{
    /// <summary>
    /// Output 成员在 <c>HWA_vTestOutput</c> 中的布局形态。
    /// 由 <see cref="OutputLayoutPlanner"/> 单点判定，各消费方只按形态分派生成文本。
    /// </summary>
    public enum OutputLayoutForm
    {
        /// <summary>数字量：位打包，每成员占 1 bit</summary>
        Digital,

        /// <summary>PWM 通道：独占 1 字节（先强对齐到字节边界），整字节传值</summary>
        PwmChannel,

        /// <summary>H 桥：同 grpName 成员两两配对，每组占 2 bit（不跨字节）</summary>
        HBridge,

        /// <summary>
        /// SA5290x 内部 PWM H 桥：方向仍由 2 bit 表示，另加 1 字节正/反转共用内部占空比
        /// （0-100，255=高阻），使用独立代码模板。
        /// </summary>
        HBridgeInternalDuty,
    }
}