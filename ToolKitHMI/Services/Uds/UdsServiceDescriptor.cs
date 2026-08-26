using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using ToolKitHMI.Models.Uds;

namespace ToolKitHMI.Services.Uds
{
    /// <summary>
    /// UDS 诊断服务模型。封装一种诊断服务（SID）的配置属性，
    /// 与 ViewModel 中 ComboBox 绑定对应。
    /// </summary>
    public class UdsServiceDescriptor : Prism.Mvvm.BindableBase
    {
        private byte _sid;
        public byte Sid { get => _sid; set => SetProperty(ref _sid, value); }

        private string _displayName = string.Empty;
        public string DisplayName { get => _displayName; set => SetProperty(ref _displayName, value); }

        private byte? _subFunctionId;
        public byte? SubFunctionId { get => _subFunctionId; set => SetProperty(ref _subFunctionId, value); }

        /// <summary>抑制正响应（功能寻址时自动设置）</summary>
        public bool SuppressPositiveResponse { get; set; }

        /// <summary>是否需要在 UI 中显示安全算法选择器（仅 0x27）</summary>
        public bool IsSecurityService => Sid == 0x27;

        /// <summary>是否需要 DID 选择器（0x22 / 0x2E / 0x2F / 0x31）</summary>
        public bool NeedsDataIdentifier => Sid is 0x22 or 0x2E or 0x2F or 0x31;

        /// <summary>是否需要数据输入区域（0x2E / 0x2F / 0x31）</summary>
        public bool NeedsDataPayload => Sid is 0x2E or 0x2F or 0x31;

        /// <summary>是否需要子功能选择器</summary>
        public bool NeedsSubFunction => Sid switch
        {
            0x10 => true, // SessionType
            0x11 => true, // ResetType
            0x19 => true, // DtcReportType
            0x28 => true, // CommunicationControlType
            0x31 => true, // RoutineControlType
            0x85 => true, // DtcControlType
            0x2F => true, // InputOutputControlType
            0x27 => true, // SecurityLevel
            _ => false
        };

        /// <summary>
        /// 判定当前服务在给定子功能下是否应自动应用 DID 预设的 DefaultValue。
        /// 将原先散落在 ViewModel 4 处的类型分支判断（DRY 违规）统一收敛到服务自描述。
        /// </summary>
        /// <param name="currentSubFunction">当前选中的子功能值（可为 null）</param>
        /// <returns>true = 应自动应用 DefaultValue；false = 不应用</returns>
        public bool ShouldApplyDefaultValue(byte? currentSubFunction) => Sid switch
        {
            // 0x2F I/O 控制：仅短期调整（ShortTermAdjustment=0x03）应用默认值
            0x2F => currentSubFunction == (byte)InputOutputControlType.ShortTermAdjustment,
            // 0x31 例程控制：仅启动例程（StartRoutine=0x01）应用默认值
            0x31 => currentSubFunction == (byte)RoutineControlType.StartRoutine,
            // 其余需要 DID 的服务（0x22 读/0x2E 写）始终自动应用默认值
            _ => NeedsDataIdentifier
        };

        /// <summary>
        /// 从单个 <see cref="UdsServiceConfig"/> 节点解析出可直接赋给 VM UI 的状态。
        /// 封装"子功能/DID/DataPayload 按 NeedsXxx 校验后解析"的职责（根因层封装），
        /// 调用方 RestoreServiceStateFromConfig 只需拿到结果后赋给 UI 属性，不再散落 Sid 分支。
        /// </summary>
        /// <param name="cfg">配置节点（若为 null 返回全默认+警告）</param>
        /// <returns>
        /// ParsedSubFunction = 解析后的子功能字节（无需子功能或未指定时为 null）；
        /// Did = DID 十六进制字符串（无需 DID 或未指定时为 null）；
        /// DataPayload = 数据净荷十六进制字符串（无需 Payload 或未指定时为 null）；
        /// Warnings = 解析或校验过程中产生的警告消息列表（可直接写日志）。
        /// </returns>
        public (byte? ParsedSubFunction, string? Did, string? DataPayload, List<string> Warnings)
            ApplyConfig([AllowNull] UdsServiceConfig cfg)
        {
            var warnings = new List<string>();
            byte? subFunc = null;
            string? did = null;
            string? payload = null;

            if (cfg == null)
            {
                warnings.Add($"[UDS] 服务 0x{Sid:X2} 未在配置文件 Services[] 中声明，使用默认值");
                return (subFunc, did, payload, warnings);
            }

            // —— SubFunction 解析（仅当前服务声明 NeedsSubFunction 时）
            if (NeedsSubFunction)
            {
                if (cfg.TryParseSubFunction(out var sf))
                {
                    subFunc = sf;
                }
                else if (!string.IsNullOrWhiteSpace(cfg.SubFunctionId))
                {
                    warnings.Add($"[UDS] 服务 0x{Sid:X2} 子功能值 '{cfg.SubFunctionId}' 解析失败，使用默认值");
                }
            }

            // —— DID 解析（无条件透传：配置写了就恢复——0x27 等非 DID 服务历史上也可存 Did，
            //    数据层不做策略裁剪，UI 是否显示 DID 输入由视图层决定；格式合法性由 VM setter 校验）
            if (!string.IsNullOrWhiteSpace(cfg.Did))
                did = cfg.Did;

            // —— DataPayload（无条件透传：同上，0x27 等服务配置中已有的净荷不丢弃）
            if (!string.IsNullOrWhiteSpace(cfg.DataPayload))
                payload = cfg.DataPayload;

            return (subFunc, did, payload, warnings);
        }

        public override string ToString() => DisplayName;
    }
}