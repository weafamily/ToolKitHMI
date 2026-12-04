using System;
using System.IO;
using System.Text.Json;
using Allinone.Models.Analog;
using Allinone.Models.Input;
using Allinone.Models.Output;

namespace Allinone.Tests.TestInfrastructure
{
    /// <summary>
    /// 数据页共享夹具：在测试输出目录生成配置文件（万级信号，拉长配置加载窗口），仅生成一次。
    /// 由 <c>WpfDispatcher</c> 集合托管（见 <see cref="WpfDispatcherCollection"/>），
    /// 使夹具生命周期与使用它的 Input/Analog/Output 数据页测试完全对齐
    /// （避免跨并行集合共享 Dispatcher 被提前关闭导致挂起）。
    /// </summary>
    public sealed class DataPageConfigFixture : IDisposable
    {
        private const int SignalCount = 10_000;

        public string InputConfigPath { get; }
        public string OutputConfigPath { get; }
        public string AnalogConfigPath { get; }

        public DataPageConfigFixture()
        {
            var filesDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Files");
            Directory.CreateDirectory(filesDir);
            InputConfigPath = Path.Combine(filesDir, "input.json");
            OutputConfigPath = Path.Combine(filesDir, "output.json");
            AnalogConfigPath = Path.Combine(filesDir, "analog.json");

            var options = new JsonSerializerOptions { WriteIndented = false };

            var input = new InputFrameConfig
            {
                Frames = { new InputFrameInfo { FrameIndex = 0, CanId = 0x5FF, CanIdHex = "0x5FF", DataLength = 64 } }
            };
            for (int i = 0; i < SignalCount; i++)
                input.Signals.Add(new InputSignalConfig
                {
                    FrameIndex = 0, ByteIdx = i % 64, BitOffset = i % 8,
                    EnumId = $"IN_SIG_{i}", Description = $"信号 {i}"
                });
            input.SignalCount = input.Signals.Count;
            File.WriteAllText(InputConfigPath, JsonSerializer.Serialize(input, options));

            var analog = new AnalogFrameConfig
            {
                Frames = { new InputFrameInfo { FrameIndex = 0, CanId = 0x5FD, CanIdHex = "0x5FD", DataLength = 64 } }
            };
            for (int i = 0; i < SignalCount; i++)
                analog.Signals.Add(new AnalogSignalConfig
                {
                    EnumId = $"AIN_{i}", AdcType = "MCU", FrameIndex = 0, ByteIdx = i % 64, BitOffset = 0
                });
            analog.SignalCount = analog.Signals.Count;
            File.WriteAllText(AnalogConfigPath, JsonSerializer.Serialize(analog, options));

            var output = new OutputFrameConfig
            {
                TestFrames = { new OutputTestFrameInfo { TestFrameIndex = 0, CanId = 0x5F0, CanIdHex = "0x5F0", DataLength = 64 } },
                Frames = { new OutputFrameInfo { FrameIndex = 0, CanId = 0x5FE, CanIdHex = "0x5FE", DataLength = 64 } }
            };
            for (int i = 0; i < SignalCount; i++)
                output.Signals.Add(new OutputSignalConfig
                {
                    EnumId = $"SO_{i}", TestFrameIndex = 0, TestByteIdx = i % 64, TestBitOffset = i % 8,
                    FrameIndex = 0, MonitorByteIdx = i % 64, MonitorBitOffset = i % 8
                });
            output.SignalCount = output.Signals.Count;
            File.WriteAllText(OutputConfigPath, JsonSerializer.Serialize(output, options));
        }

        public void Dispose()
        {
            // 配置文件保留在测试输出目录，不清理避免并行测试竞态。
            // 取消固定路径自动加载后，数据页默认只读内嵌资源，测试改以内嵌读取替身
            // （读取本夹具生成的文件）或把该路径直接传给 AsyncReloadConfiguration 使用。
        }
    }
}