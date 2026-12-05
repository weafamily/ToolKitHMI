# 项目规则

## 〇、项目概览

### 0.1 项目定位

Allinone 是面向汽车 ECU 开发调试的 HMI 工具集桌面应用，提供 CAN 报文收发与总线监控、UDS（ISO 14229）诊断、HWA IO 配置代码/JSON 生成、Excel→NVM 信号映射等能力。

### 0.2 技术栈

| 类别 | 选型 |
|------|------|
| 运行时/框架 | .NET 8（`net8.0-windows`），WPF |
| MVVM / DI | Prism 9.0（Prism.Unity 容器、Region 导航、EventAggregator） |
| 日志 | NLog（`NLog.config` 内嵌资源，AsyncWrapper + 滚动文件 10MB × 5） |
| CAN 硬件 | Kvaser（`Kvaser.CanLib` NuGet 托管封装）、TOSUN（`TSMaster.API` NuGet 托管封装），运行时动态切换 |
| Excel | ClosedXML |
| UI 增强 | VirtualizingWrapPanel、Microsoft.Xaml.Behaviors.Wpf |
| 单元测试 | xUnit + Moq + FluentAssertions + coverlet |
| 编码约定 | 全仓 UTF-8（`.editorconfig` 强制 + `RuntimeHostConfigurationOption` 将 `Encoding.Default` 设为 UTF-8） |

### 0.3 解决方案结构

```
Allinone.sln
├── Allinone/                 主应用（WPF WinExe）
│   ├── Views/ ViewModels/      页面与 VM（Prism Region 导航）
│   ├── Services/
│   │   ├── Can/                CAN 服务（Manager / Observer / Hardware / Factory / Abstractions）
│   │   ├── Uds/                UDS 协议栈（Core / Services / Security / Factory / Abstractions）
│   │   ├── HwaIoGen/           HWA IO 代码/JSON 生成
│   │   ├── Excel/              Excel 解析
│   │   └── Logging/            日志适配（LogService / NullLogService）
│   └── Models/ Globals/        数据模型与全局设施（ActivationScope、UiDispatcher 等）
├── Allinone.Tests/           单元测试（xUnit）
├── tools/UdsComplianceReport/ UDS 合规报告工具
└── docs/                       架构、页面与流程文档（agent/ views/ can-uds/ guides/ history/ todo/）
```

> 🔴 **目录结构强制规范**：新增任何文件前，必须先查阅 [docs/Directory-Structure.md](../Directory-Structure.md)——按其第四章"归位映射表"确定唯一归属目录；存量错位文件按该规范第六章 backlog 渐进收敛，禁止顺手迁移混入功能提交。

### 0.4 常用命令

```powershell
# 构建主应用
dotnet build Allinone/Allinone.csproj

# 构建测试项目（build 与 test 分离：build 只编译，不执行测试）
dotnet build Allinone.Tests/Allinone.Tests.csproj

# 运行全量测试
dotnet test Allinone.Tests/Allinone.Tests.csproj

# 运行指定测试
dotnet test Allinone.Tests/Allinone.Tests.csproj --filter "FullyQualifiedName~CanMessageSubject"

# 发布（Release：win-x64 自包含单文件）
dotnet publish Allinone/Allinone.csproj -c Release
```
