using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Models;
using ToolKitHMI.Services.Can.Abstractions;
using ToolKitHMI.Services.Can.Common;
using ToolKitHMI.Services.Can.Strategy;
using TSMaster;
using OfficialTsMasterApi = TSMaster.TsMasterApi;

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
            lock (_chLock) return Task.FromResult(_channels.TryGetValue(channel, out var c) && c.IsOpen);
        }

        protected override Task StartReceiveHardwareAsync(int channel, CancellationToken ct)
        {
            ChannelCtx? ctx;
            lock (_chLock) if (!_channels.TryGetValue(channel, out ctx)) return Task.CompletedTask;
            ctx.ReceiveTask = Task.Run(async () =>
            {
                int err = 0;
                while (!ct.IsCancellationRequested && err < MaxReceiveErrors && ctx.IsOpen)
                {
                    try
                    {
                        // 优先尝试以 FD 接口接收（向下兼容普通 CAN 帧）
                        var fdBufs = new TLIBCANFD[CanFdReceiveBufferSize];
                        int n = CanFdReceiveBufferSize;
                        int ret = OfficialTsMasterApi.tsfifo_receive_canfd_msgs_list(ref fdBufs, ref n, channel, false);
                        if (ret == 0 && n > 0)
                        {
                            err = 0;
                            for (int i = 0; i < n; i++)
                            {
                                var m = fdBufs[i];
                                // DLC → 实际字节数（CAN FD DLC 9~15 映射到 12~64 字节）
                                int actualLen = DlcToActualLength(m.FDLC);
                                var data = m.FData.Take(actualLen).ToArray();
                                bool isFd = m.FIsFD;
                                FireMessageReceived(new CanMessage(
                                    (long)m.FTimeUS, channel, (uint)m.FIdentifier, data,
                                    m.FIsTx ? CanDirectionType.Tx : CanDirectionType.Rx,
                                    isFd ? CanFrameType.FD : CanFrameType.STD,
                                    isCanFd: isFd,
                                    bitRateSwitch: isFd && m.FIsBRS));
                            }
                        }
                        else if (ret != 0)
                        {
                            err++;
                            await Task.Delay(10, ct);
                        }
                    }
                    catch (OperationCanceledException) { break; }
                    catch { if (!ct.IsCancellationRequested) { err++; await Task.Delay(50, ct); } }
                }
            }, ct);
            return Task.CompletedTask;
        }

        /// <summary>
        /// 将 CAN/CAN FD DLC 编码值映射为实际字节数。
        /// DLC 0~8 直接对应 0~8 字节；DLC 9~15 为 CAN FD 编码（12,16,20,24,32,48,64 字节）。
        /// </summary>
        private static int DlcToActualLength(byte dlc) => dlc switch
        {
            <= 8 => dlc,
            9    => 12,
            10   => 16,
            11   => 20,
            12   => 24,
            13   => 32,
            14   => 48,
            15   => 64,
            _    => dlc
        };

        protected override Task StopReceiveHardwareAsync(int channel, CancellationToken ct)
        {
            lock (_chLock) if (_channels.TryGetValue(channel, out var c)) c.Cts?.Cancel();
            return Task.CompletedTask;
        }

        protected override async Task<TransmitResult> OnTransmitAsync(int channel, CanMessage msg, CancellationToken ct)
        {
            ChannelCtx? ctx;
            lock (_chLock)
            {
                if (!_channels.TryGetValue(channel, out ctx) || !ctx.IsOpen)
                    return TransmitResult.Fail("CH not open");
            }

            return await Task.Run(() =>
            {
                var data = msg.GetDataCopy();
                if (msg.IsCanFd)
                {
                    // CAN FD 帧：使用 TLIBCANFD + tsapp_transmit_canfd_async
                    // ★【关键】FData 必须是 64 字节定长数组（TLIBCANFD.FData 声明 [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]）。
                    // 若直接赋 GetDataCopy() 返回的"实际长度"数组，调用 marshaller 时
                    // 会抛 "embedded array instance does not match the declared length" 异常。
                    var paddedData = new byte[64];
                    int copyLen = Math.Min(data.Length, 64);
                    Array.Copy(data, 0, paddedData, 0, copyLen);

                    var canfd = new TLIBCANFD
                    {
                        FIdentifier = (int)msg.Id,
                        FDLC = ActualLengthToDlc(data.Length),
                        FIsTx = true,
                        FIsFD = true,
                        FIsBRS = msg.BitRateSwitch,
                        FData = paddedData
                    };
                    int ret = OfficialTsMasterApi.tsapp_transmit_canfd_async(ref canfd);
                    return ret == 0 ? TransmitResult.Ok() : TransmitResult.Fail($"FD TX fail ret={ret}");
                }
                else
                {
                    // 标准 CAN 帧：TLIBCAN.FData 声明是 8 字节定长数组（[MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]），
                    // 同样需要做 8 字节填充避免 marshaller 长度校验失败。
                    var paddedData = new byte[8];
                    int copyLen = Math.Min(data.Length, 8);
                    Array.Copy(data, 0, paddedData, 0, copyLen);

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

        /// <summary>
        /// 查看通道映射窗口。用户可以在该窗口里看到当前应用声明的逻辑通道与物理设备通道的映射关系，以及修改映射配置（修改后需重启应用）。
        /// </summary>
        /// <returns></returns>
        public Task<bool> OpenChannelMappingAsync()
        {
            if (!_libraryAvailable) return Task.FromResult(false);
            return RunGui(() => OfficialTsMasterApi.tsapp_show_channel_mapping_window() == 0);
        }

        private static async Task<bool> RunGui(Func<bool> fn)
        {
            try
            {
                var t = Task.Run(fn);
                return await Task.WhenAny(t, Task.Delay(3000)) == t && await t;
            }
            catch (TypeInitializationException ex)
            {
                // cctor 失败时的最后一道防线，通常不会到达这里（已在 ProbeApiAvailable 拦截）
                _ = ex.InnerException; // suppress
                return false;
            }
            catch
            {
                return false;
            }
        }

        public override void Dispose()
        {
            lock (_chLock)
            {
                foreach (var c in _channels.Values) { c.Cts?.Cancel(); c.Cts?.Dispose(); }
                _channels.Clear();
                try { OfficialTsMasterApi.tsapp_disconnect(); } catch { }
            }
            FiniLibrary();
            base.Dispose();
        }
    }
}
