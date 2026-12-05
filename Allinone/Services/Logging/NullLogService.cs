using System;
using System.Runtime.CompilerServices;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Services.Logging
{
    /// <summary>
    /// 空对象日志服务（Null Object Pattern）——Release 默认（未开启诊断）由组合根注册。
    /// 所有日志方法为空操作，物理上无任何输出、不初始化 NLog、不创建 Logs/ 目录、不触碰文件系统。
    /// 与 LogService（Debug 构建的 NLog 适配器）实现同一 ILogService 契约，调用方无需感知构建配置差异。
    /// </summary>
    public sealed class NullLogService : ILogService
    {
        /// <summary>空对象不产生任何输出，热路径可据此跳过插值（P1-7）。</summary>
        public bool IsDebugEnabled => false;

        public void Debug(string message, [CallerMemberName] string caller = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) { }

        public void Info(string message, [CallerMemberName] string caller = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) { }

        public void Warn(string message, [CallerMemberName] string caller = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) { }

        public void Error(string message, [CallerMemberName] string caller = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) { }

        public void Error(Exception ex, string? message = null, [CallerMemberName] string caller = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) { }

        public void Fatal(string message, [CallerMemberName] string caller = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) { }

        public void Fatal(Exception ex, string? message = null, [CallerMemberName] string caller = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) { }

        public void Flush() { }
    }
}