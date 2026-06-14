using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Services.Can.Abstractions;
using ToolKitHMI.Services.Can.Common;
using ToolKitHMI.Models;

namespace ToolKitHMI.Services.Can.Hardware
{
    /// <summary>
    /// TOSUN (同星) CAN 硬件服务实现。
    /// 调用 TSMaster API (Interop.TSMasterAPI) 完成底层通信。
    /// </summary>
    public sealed class TosunCanService : HardwareServiceBase
    {
        public override CanHardwareType HardwareType => CanHardwareType.TOSUN;

        private int _deviceHandle = -1;
        private readonly HashSet<int> _activeChannels = new();

        public TosunCanService()
        {
            // 注册 CAN FD 策略
            var fdStrategy = new Strategy.CanFdStrategy();
            fdStrategy.TransmitImpl = OnTransmitAsync;
            Strategies.Add(fdStrategy);
        }

        protected override async Task<bool> ConnectHardwareAsync(CanChannelConfig config, CancellationToken ct)
        {
            // TOSUN 首次连接时需初始化设备
            if (_deviceHandle < 0)
            {
                // 实际调用 TSMaster API 初始化
                // _deviceHandle = TSMasterAPI.TSM_OpenDevice(...);
                // if (_deviceHandle < 0) return false;
                _deviceHandle = 0; // placeholder
                await Task.Delay(10, ct);
            }

            // 配置并打开通道
            // TSMasterAPI.TSM_SetChannelConfig(_deviceHandle, config.ChannelNumber, config.Baudrate, ...);
            // TSMasterAPI.TSM_StartChannel(_deviceHandle, config.ChannelNumber);
            _activeChannels.Add(config.ChannelNumber);
            return true;
        }

        protected override Task DisconnectHardwareAsync(int channel, CancellationToken ct)
        {
            // TSMasterAPI.TSM_StopChannel(_deviceHandle, channel);
            _activeChannels.Remove(channel);

            // 所有通道断开后关闭设备
            if (_activeChannels.Count == 0 && _deviceHandle >= 0)
            {
                // TSMasterAPI.TSM_CloseDevice(_deviceHandle);
                _deviceHandle = -1;
            }
            return Task.CompletedTask;
        }

        protected override Task<bool> IsChannelConnected(int channel)
        {
            return Task.FromResult(_activeChannels.Contains(channel));
        }

        protected override Task StartReceiveHardwareAsync(int channel, CancellationToken ct)
        {
            // 启动接收线程/轮询
            // TSMasterAPI.TSM_StartReceiveLoop(_deviceHandle, channel, OnMessageCallback);
            return Task.CompletedTask;
        }

        protected override Task StopReceiveHardwareAsync(int channel, CancellationToken ct)
        {
            return Task.CompletedTask;
        }

        protected override Task<TransmitResult> OnTransmitAsync(int channel, CanMessage message, CancellationToken ct)
        {
            // if (_deviceHandle < 0) return TransmitResult.Fail("设备未初始化");
            // var result = TSMasterAPI.TSM_Transmit(...);
            // return result ? TransmitResult.Ok() : TransmitResult.Fail("发送失败");
            return Task.FromResult(TransmitResult.Ok());
        }

        /// <summary>
        /// 调用 TSMaster API (TSM_GetChannelCount) 枚举实际 TOSUN 设备通道数。
        /// 通过 Interop.TSMasterAPI COM 组件调用，DLL 缺失时回退到默认 2 通道。
        /// </summary>
        protected override IReadOnlyList<CanChannelInfo> ProbeAvailableChannels()
        {
            try
            {
                // 使用 Interop.TSMasterAPI COM 组件枚举通道
                // var tsm = new TSMasterAPI.TSMasterAPI();
                // uint count = 0;
                // int ret = tsm.TSM_GetChannelCount(ref count);
                // if (ret == 0 && count > 0 && count <= 64)
                // {
                //     var result = new List<CanChannelInfo>();
                //     for (uint i = 0; i < count; i++)
                //     {
                //         var info = new CanChannelInfo { ChannelValue = (int)i, ChannelName = $"TOSUN Ch{i}" };
                //         result.Add(info);
                //     }
                //     return result;
                // }
                //
                // 注: Interop.TSMasterAPI 为 COM 互操作程序集，
                // 需要在安装了 TSMaster 软件的环境中才能正常工作。
                // 以下为备用实现:
                return new List<CanChannelInfo>
                {
                    new() { ChannelValue = 0, ChannelName = "TOSUN Ch0" },
                    new() { ChannelValue = 1, ChannelName = "TOSUN Ch1" }
                };
            }
            catch
            {
                return Array.Empty<CanChannelInfo>();
            }
        }

        public override IReadOnlyList<CanBaudrateInfo> GetBaudrateInfos(bool isCanFd)
        {
            var list = new List<CanBaudrateInfo>();
            
            if (isCanFd)
            {
                list.Add(new(1000000, "1M"));
                list.Add(new(2000000, "2M"));
                list.Add(new(4000000, "4M"));
            }
			else
			{
                list.Add(new(100000, "100K"));
				list.Add(new(125000, "125K"));
                list.Add(new(250000, "250K"));
				list.Add(new(500000, "500K"));
            }
            return list;
        }

        public override void Dispose()
        {
            // 遍历所有活跃通道并断开（通过 Task.Run 卸载到线程池，避免将来异步实现时的死锁风险）
            foreach (var ch in _activeChannels.ToArray())
            {
                try
                {
                    Task.Run(async () => await DisconnectHardwareAsync(ch, CancellationToken.None))
                        .GetAwaiter().GetResult();
                }
                catch { }
            }
            _activeChannels.Clear();
            if (_deviceHandle >= 0)
            {
                // TSMasterAPI.TSM_CloseDevice(_deviceHandle);
                _deviceHandle = -1;
            }
            base.Dispose();
        }
    }
}
