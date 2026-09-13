using System.Collections.Generic;

namespace Allinone.Services.Uds.Common
{
    /// <summary>
    /// 诊断服务与所需会话等级的映射常量。
    /// </summary>
    public static class UdsSessionRequirements
    {
        /// <summary>
        /// 需要 Extended 会话的诊断服务 SID 集合。
        /// 由责任链会话校验（SessionCheckHandler）使用，仅用于日志提示（不拦截）。
        /// 不包含 0x10(SessionControl)/0x22(ReadDataByIdentifier)/0x19(ReadDTCInformation)/0x3E(TesterPresent)
        /// 等 Default 会话即可执行的服务，亦不包含 0x34/0x36/0x37/0x38 等需 Programming 会话的刷写服务。
        /// </summary>
        public static readonly IReadOnlySet<byte> ExtendedSessionServices = new HashSet<byte>
        {
            0x11, // ECUReset
            0x27, // SecurityAccess
            0x2E, // WriteDataByIdentifier
            0x2F, // InputOutputControlByIdentifier
            0x31, // RoutineControl
            0x28, // CommunicationControl
            0x85, // ControlDTCSetting
            0x14, // ClearDiagnosticInformation
            0x23  // ReadMemoryByAddress
        };
    }
}
