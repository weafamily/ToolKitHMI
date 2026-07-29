using System;

namespace ToolKitHMI.Services.Can.Common
{
    /// <summary>
    /// CAN 操作结果封装。
    /// 提供操作是否成功、错误描述、详细异常信息。
    /// 替代原有的 bool 返回值，使调用方可区分不同的失败原因。
    /// </summary>
    public readonly struct CanOperationResult
    {
        /// <summary>操作是否成功</summary>
        public bool IsSuccess { get; }

        /// <summary>失败时的错误描述信息（用户可读）</summary>
        public string? ErrorMessage { get; }

        /// <summary>失败时的异常对象（可用于详细日志和调试）</summary>
        public Exception? Exception { get; }

        /// <summary>驱动层错误码（如果有）</summary>
        public int ErrorCode { get; }

        /// <summary>成功的结果实例</summary>
        public static CanOperationResult Success => new(true, null, null, 0);

        public CanOperationResult(bool isSuccess, string? errorMessage, Exception? exception, int errorCode = 0)
        {
            IsSuccess = isSuccess;
            ErrorMessage = errorMessage;
            Exception = exception;
            ErrorCode = errorCode;
        }

        /// <summary>隐式转换为 bool，兼容现有调用代码</summary>
        public static implicit operator bool(CanOperationResult result) => result.IsSuccess;

        /// <summary>创建失败结果</summary>
        public static CanOperationResult Fail(string message, Exception? ex = null, int errorCode = 0)
            => new(false, message, ex, errorCode);

        public override string ToString()
            => IsSuccess
                ? "Success"
                : $"Failed: {ErrorMessage} (Code={ErrorCode})";
    }
}