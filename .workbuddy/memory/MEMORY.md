# ToolKitHMI 项目长期记忆

## 项目定位
汽车诊断 HMI 工具箱，面向 CAN 总线通信与 UDS 协议诊断的桌面工具。

## 技术栈
- C# / .NET 8 / WPF（net8.0-windows）
- Prism.Unity 9.0.537（MVVM + DI + 导航）
- NLog 6.1.3（日志）
- 硬件 SDK：Kvaser CANlib、TSMaster API（TOSUN）

## 架构要点
- 严格遵循 MVVM 分层，View 通过 AutoWireViewModel 与 ViewModel 绑定
- DI 容器：Prism Unity，App.xaml.cs 为组合根
- 导航：Prism RegionManager（ContentRegion + SideBarRegion），支持 INavigationAware / IDestructible 生命周期
- CAN 层：5层（Manager/Factory/Observer/Strategy/Hardware），全接口化，依赖倒置
- UDS 层：12种 GoF 设计模式，基于 ISO 14229-1 / ISO 15765-2
- 线程安全：ConcurrentDictionary、SemaphoreSlim、Channel<T>、ReaderWriterLockSlim 全面应用

## 文件结构（关键目录）
- Views/：7个视图
- ViewModels/：7个 ViewModel
- Services/Can/：CAN 服务（Abstractions/Common/Strategy/Hardware/Factory/Observer/Manager）
- Services/Uds/：UDS 协议栈（Interfaces/Core/Services/Factory/Command/Pipeline/Events/Builder/Adapter/Decorator）
- Models/：CanChannelInfo、CanMessageModel、MenuItemModel、UdsModels
- Converters/：8种值转换器
- Behaviors/：HexByteInputBehavior
- Globals/：BatchObservableCollection

## 已完成优化（设计文档记录）
- CAN v1.2：消息通知去重、ICanServiceManager 接口化、Factory 组合根注册、Channel 发送队列、硬件切换观察者泄漏修复
- CAN v1.1：双重锁去除、ChannelStatusInfo IEquatable、CanMessage.Dlc→DataLength 重命名
