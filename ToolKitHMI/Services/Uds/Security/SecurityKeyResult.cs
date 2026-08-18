namespace ToolKitHMI.Services.Uds.Security
{
    /// <summary>
    /// 安全密钥计算结果（P1-12 ② 修复）。
    /// <para>
    /// 值对象：把"密钥计算"的成败表达为<b>业务结果</b>而非异常逃逸——
    /// 算法实现是插件扩展点（可抛 <see cref="ArgumentException"/> 等参数异常），
    /// 由 <see cref="SecurityAlgorithmManager"/> 在适配边界捕获并转换为本结果，
    /// 调用方（协议栈）无需 try/catch 即可安全消费。
    /// 与 <c>SaveFileResult</c>（P0-9）同构。
    /// </para>
    /// </summary>
    public sealed class SecurityKeyResult
    {
        /// <summary>是否计算成功</summary>
        public bool Success { get; }

        /// <summary>计算出的密钥（Success=true 时非空）</summary>
        public byte[]? Key { get; }

        /// <summary>失败原因（Success=false 时的友好错误信息）</summary>
        public string? ErrorMessage { get; }

        private SecurityKeyResult(bool success, byte[]? key, string? errorMessage)
        {
            Success = success;
            Key = key;
            ErrorMessage = errorMessage;
        }

        /// <summary>成功结果</summary>
        public static SecurityKeyResult Ok(byte[] key)
        {
            if (key == null) throw new System.ArgumentNullException(nameof(key));
            return new SecurityKeyResult(true, key, null);
        }

        /// <summary>失败结果（含原因）</summary>
        public static SecurityKeyResult Fail(string errorMessage)
        {
            if (string.IsNullOrWhiteSpace(errorMessage))
                throw new System.ArgumentException("错误信息不能为空", nameof(errorMessage));
            return new SecurityKeyResult(false, null, errorMessage);
        }
    }
}
