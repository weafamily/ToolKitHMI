using System;

namespace ToolKitHMI.Globals
{
    /// <summary>
    /// 文本文件保存操作结果（不可变值对象，P0-9 修复）。
    /// 保存失败以结果对象表达（含友好错误信息），而非让 IO 异常逃逸到命令层。
    /// </summary>
    public sealed class SaveFileResult
    {
        /// <summary>是否保存成功</summary>
        public bool Success { get; }

        /// <summary>失败时的友好错误信息；成功时为 null</summary>
        public string? ErrorMessage { get; }

        private SaveFileResult(bool success, string? errorMessage)
        {
            Success = success;
            ErrorMessage = errorMessage;
        }

        /// <summary>保存成功结果。</summary>
        public static SaveFileResult Ok() => new(true, null);

        /// <summary>保存失败结果（含友好错误信息）。</summary>
        public static SaveFileResult Fail(string message) => new(false, message);
    }
}
