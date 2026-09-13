namespace Allinone.Services.Uds.Common
{
    /// <summary>路试控制类型 (SID 0x31)</summary>
    public enum RoutineControlType : byte
    {
        StartRoutine = 0x01,
        StopRoutine = 0x02,
        RequestRoutineResults = 0x03
    }
}
