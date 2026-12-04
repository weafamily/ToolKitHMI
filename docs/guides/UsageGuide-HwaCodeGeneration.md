# HWA 代码生成 — 使用手册

> 面向 ECU 开发/调试人员，用入口：主界面「HWA 生成」→ **HWA 代码生成**页。
> 用途：把 MCU 侧的 HWA 输入/输出/ADC 枚举定义解析为可直接编译进 ECU 工程的 `.c` 源文件。

---

## 1. 一句话流程

**拖入 .h 头文件（可选配 .c 配置源）→ 解析枚举 → 勾选所需成员 → 生成代码 → 预览校对 → 保存 .c**

---

## 2. 需要准备的输入文件

解析时**必须**把这些文件一并拖入（支持多选 / 多次追加）：

| 文件 | 作用 | 备注 |
|---|---|---|
| `hwa_inputs\hwa_inputs_cfg.h` | Input/ADC 枚举定义 | 核心，自足 |
| `hwa_inputs\hwa_inputs.h`、`hwa_inputs_itf.h` | 接口/结构 | 可选，辅助 |
| `hwa_outputs\hwa_outputs_cfg.h` | Output 枚举定义 | 需要 Output 时必带 |
| `hwa_outputs\hwa_outputs.c`、`hwa_outputs\hwa_outputs_cfg.c` | `c_s_DOUT_CONFIG` 输出配置 | 需要 PWM/输出时必带 |
| `hwa_YTM32\hwa_YTM32Config1.h`、`hwa_YTM32Config2.h` | **X-Macro 宏定义来源** | `INPUTS_ENUM` 内嵌 `SLAVE1/2_DIGITAL_INPUT_TABLE` 时**必须**拖入，否则 Slave 输入信号全部丢失 |

> ⚠️ 系统不自动跟随 `#include`，宏定义所在的 config 文件请务必手动一起拖入。

### 关于 `hwa_YTM32Config1.h` / `hwa_YTM32Config2.h` 的枚举识别

这两个文件**本身不会被当作枚举目标解析**（文件名不含 `INPUT`/`OUTPUT`，`InferTargetsAndCategories` 返回空，见 §4 表格）。它们的作用是**提供被内嵌枚举引用的 X-Macro 宏定义**：

| 宏 | 由谁引用 | 作用 |
|---|---|---|
| `SLAVE1_DIGITAL_INPUT_TABLE`（Config1） | `INPUTS_ENUM` 内嵌 | 展开为 Slave1 全部数字输入信号（`SI_S1_*_IN`）成员 |
| `SLAVE2_DIGITAL_INPUT_TABLE`（Config2） | `INPUTS_ENUM` 内嵌 | 展开为 Slave2 全部数字输入信号成员 |
| `AI1/AI2_DEFINE`、`DI1/DI2_DEFINE` | 上述表宏 | 函数宏，`DIx_DEFINE(name,type,mux,ch)` 取第一个实参 `name` 作为成员名 |

**ADC（Slave 模拟输入）与唤醒表（仅当被枚举内嵌引用时才展开）**：

| 宏 | 由谁引用 | 作用 |
|---|---|---|
| `SLAVE1_ANALOG_INPUT_TABLE` / `SLAVE2_ANALOG_INPUT_TABLE` | ADC 相关枚举（如 `AN_*_ENUM`）内嵌 | 展开为 Slave1/Slave2 全部模拟输入信号（`S1AI_*_AN`），由 `AI1/AI2_DEFINE` 展开 |
| `SLAVE1_WKUP_TABLE` / `SLAVE2_WKUP_TABLE` | 唤醒 ID 枚举（若有）内嵌 | 展开为唤醒信号（`S1_WKUP_*_IN`），由 `SLAVE1/2_WKUP_DEF` 展开 |

> 表宏是否参与结果，取决于**目标枚举体里是否内嵌引用了该 token**。例如本工程
> `INPUTS_ENUM` 只内嵌 `SLAVE1/2_DIGITAL_INPUT_TABLE`，故 ANALOG / WKUP 表宏虽存在于
> config 文件中、也会被收集进宏上下文，但**未被任何目标枚举引用，不会产生成员**——
> 这正是"识别细节"的关键：宏是否展开，取决于 target 枚举体内的 token 引用，而非宏自身是否存在。

展开关系（以 Config1 的 Slave1 为例）：

```c
// Config1.h 中的定义：
#define DI1_DEFINE(name, type, mux, ch) name
#define SLAVE1_DIGITAL_INPUT_TABLE \
        DI1_DEFINE(SI_S1_F_WIPER_LOW_SPEED_OUT_DIAG_IN, ...), ...

// INPUTS_ENUM 内嵌的 token 在解析前被展开为真实成员：
SLAVE1_DIGITAL_INPUT_TABLE  →  SI_S1_F_WIPER_LOW_SPEED_OUT_DIAG_IN, SI_S1_HORN_CONTROL_OUT_DIAG_IN, ...
```

- 若仅解析 Output / ADC，且目标枚举**未**内嵌 `SLAVE*_DIGITAL_INPUT_TABLE`，可不拖这两个 config 文件；
- 只要 `INPUTS_ENUM` 内嵌了 Slave 表（绝大多数输入工程如此），就必须拖入，否则宏 token 会被当成一个字面伪成员，真实 Slave 信号全部丢失、索引错位。

---

## 3. 操作步骤

1. **拖入文件**：把上面的 .h / .c 拖到虚线区域，或点「选择文件」（支持多选）。
   状态栏会显示 `已加载 N 个 .h + M 个 .c 文件`。
2. **解析枚举**：点「解析枚举」，右侧出现已识别成员列表。
3. **勾选成员**：
   - 默认全选；取消勾选 = 生成时该行以 `//` 注释保留（位序不变）。
   - 顶部开关可整体显示/隐藏某类别（输入 / 输出 / ADC）。
   - 搜索框可按关键字过滤成员。
4. **生成代码**：点「生成代码」，下方预览窗口即时更新（可切换：CAN / CAN FD）。
5. **保存**：点「保存」，选目标路径写入 `.c`（UTF-8 无 BOM）。

> 「生成代码」「保存」需在解析出成员后可用；全部成员被取消勾选时会提示「请至少勾选一项」。

---

## 4. 会识别哪些枚举

| 按文件名包含 | 识别枚举 | 类别 |
|---|---|---|
| `INPUT` | `INPUTS_ENUM` | 输入 |
| `INPUT` | `AN_MCU_ENUM` | ADC-MCU |
| `INPUT` | `AN_MUX_ENUM` | ADC-MUX |
| `OUTPUT` | `OUTPUTS_ENUM` | 输出 |

**X-Macro 自动展开**：枚举内嵌的 `SLAVE1/2_DIGITAL_INPUT_TABLE` 等宏 token 会被自动还原为真实成员名序列（由 `hwa_YTM32Config1.h/2.h` 提供宏定义），不再产生错误伪成员、索引不错位。

---

## 5. 生成哪些函数

| 段 | 函数 | 说明 |
|---|---|---|
| 段2 | `InputMonitor()` | 输入|= 位打包 + 每帧发送 |
| 段3 | `HWA_vTestInput()` | 输入 ^= 位打包 + 拷贝到全局 |
| 段4 | `OutputMonitor()` | 输出读取（PWM 类与 `L9305_POINT_OUT` → `((x>0)?1:0)` 归一化，其余已知类型与未识别类型 → 裸调用 `x`）。PWM 类含 `PWM_OUT` / `SA521xxhhp_PWM_OUT` / `YTM32_PWM_OUT` / `SA5290x_INTPWM_OUT`。**H 桥组成员例外**：状态值为 `TLE9210X_LOW/HIGH/CTRLZ/HIGHZ`，按 `>0 && !=HIGHZ` 记为 1（`LOW(0)`、`HIGHZ(255)` → 0），避免 HIGHZ 被 `>0` 误判 |
| 段5 | `HWA_vTestOutput()` | H 桥 / PWM / 数字量解包（布局由 `OutputLayoutPlanner` 单点规划） |
| 段6 | `HWA_IO_Test_Message_Received_Callout()` | `#ifdef IO_TEST` + `memcpy` |
| 段7 | `AdcMonitor()` | ADC-MCU 每成员 1 字节槽 / ADC-MUX 每成员 8 通道 |

文件头注释自动标注来源文件与生成时间。生成数组长度按帧长：CAN=8 字节，CAN FD=64 字节。

**Output 消息缓冲布局由 `OutputLayoutPlanner` 单点规划**（`Services/HwaIoGen/Common/`）：输入「Output 成员表 + `c_s_DOUT_CONFIG` + 帧长」，输出每个成员的 `(形态, 绝对字节, 位偏移)`、H 桥分组与真实占用字节数 / 帧数。四种形态：

| 形态 | 触发 | 占用 |
|---|---|---|
| 数字量 | 其余 Output 成员 | 1 bit 位打包 |
| PWM 通道 | `IsPwm`（`outputType` 或 `grpName` 含 "PWM"，且未构成 H 桥组） | 独占 1 字节（先强对齐到字节边界，丢弃当前半字节） |
| H 桥 | `outputType` 为 `DRV780X_PWM_OUT` / `SILM9210x_PWM_OUT`，且同 `portName`（芯片选择器）内两成员的 `pinIndex` 通道号构成相邻奇偶对（1,2）(3,4)(5,6)(7,8) | 2 bit，不跨字节（剩余 1 bit 时整组跳下一字节）；`pinIndex` 无法提取通道号、或相邻通道号不成对的成员退回 PWM 通道 |
| H 桥 + 共用占空比 | 同上，但组内成员 `outputType` 为 `SA5290x_INTPWM_OUT`（内部 PWM 模式） | 2 bit 方向位 + **1 字节正/反转共用占空比**（`HBridgeGroupPlan.DutyByteIdx`，强对齐到字节边界）；`HWA_SetOutput` 参数即 0-100 占空比，故不能复用 `TLE9210X_HIGH`（仅 1% 占空比） |

段1 全局缓冲声明、段5 生成器、段6 接收回调帧数与 VM 预览帧数**共用同一规划结果**，避免四处各自用 `IsPwm` 启发式重推导致口径分叉（旧估算式 `PWM 数 + ⌈非PWM/8⌉` 漏计 PWM 强对齐丢弃的半字节，数字量与 PWM 交替时会欠分配数组）。

### 5.1 函数 ↔ 枚举类型对应关系（维护必读）

每个生成函数由 `MemberCategory`（类别）决定消费哪些枚举；类别再映射回 §4 识别的枚举名：

| 生成函数 | 消费类别(`MemberCategory`) | 对应枚举（§4） | 说明 |
|---|---|---|---|
| `InputMonitor()`（段2） | `Input` | `INPUTS_ENUM` | 输入位打包，含 X-Macro 展开的 Slave1/2 数字输入 |
| `HWA_vTestInput()`（段3） | `Input` | `INPUTS_ENUM` | 与 InputMonitor 同布局，仅 ^= 与拷贝全局 |
| `OutputMonitor()`（段4） | `Output` | `OUTPUTS_ENUM` | 输出读取，PWM 类（`PWM_OUT` / `SA521xxhhp_PWM_OUT` / `YTM32_PWM_OUT`）与 `L9305_POINT_OUT` 归一化为 `((x>0)?1:0)`；其余已知类型（数字/驱动开关量）与未识别类型回落裸调用 |
| `HWA_vTestOutput()`（段5） | `Output` | `OUTPUTS_ENUM` | 输出解包（H 桥 / PWM / 数字量），依赖 `c_s_DOUT_CONFIG`；布局由 `OutputLayoutPlanner` 单点规划 |
| `HWA_IO_Test_Message_Received_Callout()`（段6） | `Output` | `OUTPUTS_ENUM` | PDU 接收回调，入参布局按 OutputMonitor 位打包 |
| `AdcMonitor()`（段7） | `AdcMcu` + `AdcMux` | `AN_MCU_ENUM` + `AN_MUX_ENUM` | MCU 段在前每成员 1 槽，MUX 段在后每成员 8 槽 |

> **对应关系要点**：
> - 类别 —— 枚举 —— 函数三者的映射由 `InferTargetsAndCategories`（文件名 → 类别）+
>   `HwaCodeGenService` 构造时注入的各生成器 `MemberCategory` 约定，共同决定；
>   改动任一字母映射表需三处同步（见 `HwaCodeGenService.cs` 生成器列表、`HeaderParser.InferTargetsAndCategories`）。
> - 枚举 → 类别的归属见 §4；本节是「类别 → 函数」的消费侧，两条链路在 `MemberCategory` 汇合。
> - 增删某一类别时，需同步检查：生成器列表（是否有该类别实例）、Adc 哨兵过滤逻辑（仅 AdcMcu/Mux）。

---

## 6. 关键校验点

- **是否生成了 `//` 前缀行**：对应你取消勾选的成员，属正常。
- **PWM 输出**：预览含 `((HWA_GetOutputStatus(X)>0)?1:0)`，说明该输出被识别为 PWM（来自 `.c` 的 `c_s_DOUT_CONFIG`）。
- **ADC-MUX 槽位**：MUX 成员行尾含 `// +CH1..CH7`。
- **未识别到任何枚举**：提示「未找到任何目标枚举定义」——检查文件名是否含 `INPUT`/`OUTPUT`，以及 `hwa_YTM32Config1.h/2.h` 是否已拖入。

---

## 7. 常见问题

| 问题 | 处理 |
|---|---|
| Slave 输入信号缺失 / 索引错位 | 拖入 `hwa_YTM32Config1.h` 和 `hwa_YTM32Config2.h` |
| 找不到目标枚举 | 文件是否含 `INPUT`/`OUTPUT`；或内容被 `#if 0` 屏蔽 |
| PWM 输出识别不对 | 确保拖入含 `c_s_DOUT_CONFIG` 的 `.c`（`hwa_outputs.c`） |
| 保存后文件乱码 | 本项目固定写 UTF-8 无 BOM，请确认下游工具链接受该编码 |

---

*本手册对应 Allinone「HWA 代码生成」页面；架构细节见 `docs/views/HwaCodeGenerationView-View.md`。*