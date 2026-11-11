using System;
using System.Collections.Generic;
using System.Linq;
using Allinone.Models.Hwa;

namespace Allinone.Services.HwaIoGen
{
    /// <summary>
    /// Output 消息缓冲布局单点规划器。
    /// 输入「Output 成员表 + DOUT 配置 + 帧长」，输出每个成员的形态 / 绝对字节 / 位偏移、
    /// H 桥分组、真实占用字节数与帧数；<c>HWA_vTestOutput</c> 生成器、全局缓冲声明、
    /// 接收回调与预览帧数四处共用同一结果，避免各自用字符串启发式重推导致口径分叉。
    /// <para>
    /// 等价性约定：逐成员的 <c>(ByteIdx, BitIdx)</c> 与既有光标推进算法完全一致；
    /// 唯一修正是 <see cref="OutputLayout.TotalBytes"/> 取真实占用量——
    /// 旧估算式（PWM 数 + ceil(非 PWM 数 / 8)）漏计「PWM 字节强对齐」丢弃的半字节，
    /// 数字量与 PWM 通道交替时会欠分配数组，导致生成代码引用未声明的消息数组。
    /// </para>
    /// </summary>
    public static class OutputLayoutPlanner
    {
        /// <summary>
        /// 规划 Output 消息缓冲布局。
        /// </summary>
        /// <param name="outputMembers">全部 Output 成员（含未勾选，未勾选成员同样占位序）</param>
        /// <param name="doutConfigByName">成员名 → DOUT 配置索引（用于判定 H 桥分组）</param>
        /// <param name="bytesPerFrame">每帧字节数（CAN=8 / CANFD=64）</param>
        /// <returns>布局结果</returns>
        /// <exception cref="ArgumentNullException">成员表或配置索引为 null</exception>
        /// <exception cref="ArgumentOutOfRangeException">帧长小于 1</exception>
        public static OutputLayout Plan(
            IReadOnlyList<EnumMemberModel> outputMembers,
            IReadOnlyDictionary<string, DoutConfigModel> doutConfigByName,
            int bytesPerFrame)
        {
            if (outputMembers == null) throw new ArgumentNullException(nameof(outputMembers));
            if (doutConfigByName == null) throw new ArgumentNullException(nameof(doutConfigByName));
            if (bytesPerFrame < 1) throw new ArgumentOutOfRangeException(nameof(bytesPerFrame));

            // 遍历顺序固定按 GlobalIndex 升序（与既有生成器一致）
            var ordered = outputMembers.OrderBy(m => m.GlobalIndex).ToList();

            // ── 1) H 桥分组：仅 DRV780X_PWM_OUT / SILM9210x_PWM_OUT / SA5290x_INTPWM_OUT 三种半桥驱动输出参与 ──
            // 这三种驱动芯片以「portName（芯片选择器）+ 相邻奇偶通道对」定义 H 桥：同一芯片的奇数通道
            // 2k-1 与其 +1 通道 2k（如 DR780X_CHANNEL_3 / _4）成组。其余输出类型（含 grpName 含 "PWM"
            // 的 SA521xxhhp 单通道 PWM）不构成 H 桥组，按「PWM 通道 / 数字量」分支处理。
            // 配对规则：通道号必须构成相邻奇偶对 (1,2)(3,4)(5,6)(7,8)。
            // 通道号缺失、或相邻通道号不成对的成员不构成 H 桥组，退回 PWM 通道分支处理。
            var hBridgeCandidates = new Dictionary<string, List<EnumMemberModel>>();
            foreach (var m in outputMembers)
            {
                if (!doutConfigByName.TryGetValue(m.MemberName, out var cfg)
                    || !IsHBridgeOutputType(OutputTypeClassifier.Classify(cfg.OutputType)))
                    continue;

                if (!hBridgeCandidates.TryGetValue(cfg.PortName, out var list))
                {
                    list = new List<EnumMemberModel>();
                    hBridgeCandidates[cfg.PortName] = list;
                }

                list.Add(m);
            }

            var pairedGroups = new List<(string GroupKey, List<EnumMemberModel> Members)>();
            foreach (var pair in hBridgeCandidates)
            {
                // 先按通道号升序排列，再自左向右扫描相邻两项
                var byPin = pair.Value
                    .Select(m => (Member: m, Pin: doutConfigByName[m.MemberName].PinIndexNumber))
                    .Where(x => x.Pin.HasValue)
                    .OrderBy(x => x.Pin!.Value)
                    .ToList();

                for (int i = 0; i + 1 < byPin.Count; i++)
                {
                    int pin = byPin[i].Pin!.Value;
                    // 仅以奇数通道为组首，且下一成员恰为其 +1 通道时成组
                    if (pin % 2 == 0 || byPin[i + 1].Pin!.Value != pin + 1)
                        continue;

                    pairedGroups.Add((pair.Key, new List<EnumMemberModel> { byPin[i].Member, byPin[i + 1].Member }));
                    i++; // 偶通道成员已被本组消费
                }
            }

            // 组序按组首成员 GlobalIndex 升序（组首索引唯一，排序结果确定）
            pairedGroups.Sort((a, b) => a.Members[0].GlobalIndex.CompareTo(b.Members[0].GlobalIndex));

            var groupIndexByMember = new Dictionary<EnumMemberModel, int>();
            for (int g = 0; g < pairedGroups.Count; g++)
            {
                foreach (var m in pairedGroups[g].Members)
                    groupIndexByMember[m] = g;
            }

            // ── 2) 光标推进：H 桥 2 bit（SA5290x 另加 1 字节共用占空比）/ PWM 1 字节（先强对齐）/ 数字量 1 bit ──
            var entries = new List<OutputLayoutEntry>(ordered.Count);
            var groupPlans = new HBridgeGroupPlan?[pairedGroups.Count];

            int byteIdx = 0;
            int bitIdx = 0;

            foreach (var m in ordered)
            {
                if (groupIndexByMember.TryGetValue(m, out int groupIndex))
                {
                    // 组位置在组首成员处一次性分配，后续成员复用
                    if (groupPlans[groupIndex] == null)
                    {
                        if (bitIdx > 6)
                        {
                            byteIdx++;
                            bitIdx = 0;
                        }

                        int dirByteIdx = byteIdx;
                        int dirBitIdx = bitIdx;
                        bitIdx += 2;
                        if (bitIdx >= 8)
                        {
                            byteIdx++;
                            bitIdx = 0;
                        }

                        // SA5290x 内部 PWM：2 bit 方向位之外再占 1 字节正/反转共用占空比
                        bool isDutyControlled =
                            doutConfigByName.TryGetValue(pairedGroups[groupIndex].Members[0].MemberName, out var groupCfg)
                            && OutputTypeClassifier.Classify(groupCfg.OutputType) == OutputTypeKind.SA5290x_INTPWM_OUT;

                        int dutyByteIdx = -1;
                        if (isDutyControlled)
                        {
                            // 占空比按整字节下发，先强对齐丢弃当前字节剩余位
                            if (bitIdx > 0)
                            {
                                byteIdx++;
                                bitIdx = 0;
                            }

                            dutyByteIdx = byteIdx;
                            byteIdx++;
                            bitIdx = 0;
                        }

                        groupPlans[groupIndex] = new HBridgeGroupPlan
                        {
                            GroupKey = pairedGroups[groupIndex].GroupKey,
                            MemberNames = pairedGroups[groupIndex].Members.Select(x => x.MemberName).ToList(),
                            ByteIdx = dirByteIdx,
                            BitIdx = dirBitIdx,
                            DutyByteIdx = dutyByteIdx,
                        };
                    }

                    var plan = groupPlans[groupIndex]!;
                    int ordinal = pairedGroups[groupIndex].Members.FindIndex(x => ReferenceEquals(x, m));

                    entries.Add(new OutputLayoutEntry
                    {
                        MemberName = m.MemberName,
                        GlobalIndex = m.GlobalIndex,
                        Form = plan.IsDutyControlled ? OutputLayoutForm.HBridgeInternalDuty : OutputLayoutForm.HBridge,
                        ByteIdx = plan.ByteIdx,
                        BitIdx = plan.BitIdx + ordinal,
                        GroupIndex = groupIndex,
                    });
                }
                else if (m.IsPwm)
                {
                    // 强对齐：丢弃当前字节剩余半字节，PWM 通道独占整字节
                    if (bitIdx > 0)
                    {
                        byteIdx++;
                        bitIdx = 0;
                    }

                    entries.Add(new OutputLayoutEntry
                    {
                        MemberName = m.MemberName,
                        GlobalIndex = m.GlobalIndex,
                        Form = OutputLayoutForm.PwmChannel,
                        ByteIdx = byteIdx,
                        BitIdx = 0,
                        GroupIndex = -1,
                    });

                    byteIdx++;
                    bitIdx = 0;
                }
                else
                {
                    entries.Add(new OutputLayoutEntry
                    {
                        MemberName = m.MemberName,
                        GlobalIndex = m.GlobalIndex,
                        Form = OutputLayoutForm.Digital,
                        ByteIdx = byteIdx,
                        BitIdx = bitIdx,
                        GroupIndex = -1,
                    });

                    bitIdx++;
                    if (bitIdx >= 8)
                    {
                        byteIdx++;
                        bitIdx = 0;
                    }
                }
            }

            // ── 3) 真实占用量：光标末态仍留有半字节则计入当前字节 ──
            int totalBytes = Math.Max(1, byteIdx + (bitIdx > 0 ? 1 : 0));
            int frameCount = Math.Max(1, (totalBytes + bytesPerFrame - 1) / bytesPerFrame);

            return new OutputLayout
            {
                Entries = entries,
                HBridgeGroups = groupPlans.Where(p => p != null).Select(p => p!).ToList(),
                TotalBytes = totalBytes,
                FrameCount = frameCount,
            };
        }

        /// <summary>
        /// 是否为参与 H 桥 PWM 控制代码生成的输出类型——<see cref="OutputTypeKind.DRV780X_PWM_OUT"/> /
        /// <see cref="OutputTypeKind.SILM9210x_PWM_OUT"/> / <see cref="OutputTypeKind.SA5290x_INTPWM_OUT"/>
        /// 三种半桥驱动输出。其余类型（含
        /// <see cref="OutputTypeKind.SA521xxhhp_PWM_OUT"/> 等单通道 PWM）不构成 H 桥组。
        /// </summary>
        private static bool IsHBridgeOutputType(OutputTypeKind kind)
            => kind is OutputTypeKind.DRV780X_PWM_OUT
                or OutputTypeKind.SILM9210x_PWM_OUT
                or OutputTypeKind.SA5290x_INTPWM_OUT;
    }
}