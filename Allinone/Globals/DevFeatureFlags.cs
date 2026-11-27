using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;

namespace Allinone.Globals
{
    /// <summary>
    /// 开发期功能开关（不参与业务配置，不随 Release 发布启用）。
    /// <para>
    /// 读取顺序：环境变量优先，其次为可执行文件同目录的 <c>dev-options.json</c>；
    /// 两者都不存在或解析失败时一律按“关闭”处理，保证默认行为与未引入开关前完全一致。
    /// </para>
    /// <para>
    /// 注意：本类在组合根 <c>App.xaml.cs</c> 配置容器时即被读取，
    /// 因此必须无依赖、无日志门面依赖、失败不抛出（仅 Debug 输出），避免影响启动。
    /// </para>
    /// </summary>
    public static class DevFeatureFlags
    {
        /// <summary>启用虚拟 CAN 驱动的环境变量名（取值 1/true/0/false）。</summary>
        public const string VirtualCanEnvVar = "ALLINONE_ENABLE_VIRTUAL_CAN";

        /// <summary>启用虚拟对端演示流量的环境变量名（取值 1/true/0/false）。</summary>
        public const string VirtualCanDemoEnvVar = "ALLINONE_VIRTUAL_CAN_DEMO";

        private const string OptionsFileName = "dev-options.json";

        private static readonly Lazy<DevOptions> s_options =
            new(LoadOptions, LazyThreadSafetyMode.ExecutionAndPublication);

        /// <summary>
        /// 是否启用虚拟 CAN 驱动（驱动下拉框出现 "VIRTUAL" 并注册对应后端）。
        /// 默认关闭；Debug 构建可通过随构建输出的 dev-options.json 开关。
        /// </summary>
        public static bool VirtualCanEnabled
            => ReadEnvironmentBoolean(VirtualCanEnvVar) ?? s_options.Value.EnableVirtualCan;

        /// <summary>
        /// 是否启用虚拟对端的演示流量（仅虚拟驱动生效）：
        /// 通道进入接收状态后周期注入 Rx 演示报文，让无硬件时接收列表也有数据。
        /// 默认关闭；需在开启 <see cref="VirtualCanEnabled"/> 的前提下才有效。
        /// </summary>
        public static bool VirtualCanDemoTraffic
            => ReadEnvironmentBoolean(VirtualCanDemoEnvVar) ?? s_options.Value.VirtualCanDemoTraffic;

        private static DevOptions LoadOptions()
        {
            try
            {
                string path = Path.Combine(AppContext.BaseDirectory, OptionsFileName);
                if (!File.Exists(path))
                    return new DevOptions();

                string json = File.ReadAllText(path);
                return JsonSerializer.Deserialize<DevOptions>(
                           json,
                           new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                       ?? new DevOptions();
            }
            catch (Exception ex)
            {
                // 开发开关属于非关键路径：读取/解析失败按关闭处理，不允许影响应用启动
                Debug.WriteLine($"[DevFeatureFlags] 读取 {OptionsFileName} 失败，按全部关闭处理: {ex.Message}");
                return new DevOptions();
            }
        }

        private static bool? ReadEnvironmentBoolean(string name)
        {
            string? raw = Environment.GetEnvironmentVariable(name);
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            return raw.Trim().ToLowerInvariant() switch
            {
                "1" or "true" or "yes" or "on" => true,
                "0" or "false" or "no" or "off" => false,
                _ => null,
            };
        }

        /// <summary>dev-options.json 的模型（字段缺失一律为 false）。</summary>
        private sealed class DevOptions
        {
            public bool EnableVirtualCan { get; set; }

            public bool VirtualCanDemoTraffic { get; set; }
        }
    }
}
