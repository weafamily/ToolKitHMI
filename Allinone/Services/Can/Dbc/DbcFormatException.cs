using System;

namespace Allinone.Services.Can.Dbc
{
    /// <summary>
    /// DBC 文件格式错误（语法无法识别、缺少帧定义等）。
    /// <para>
    /// 与 IO 异常区分：调用方可据此提示“文件不是有效 DBC”，而不是“文件打不开”。
    /// </para>
    /// </summary>
    public sealed class DbcFormatException : Exception
    {
        /// <summary>创建格式错误异常。</summary>
        public DbcFormatException(string message) : base(message) { }

        /// <summary>创建带内部异常的格式错误异常。</summary>
        public DbcFormatException(string message, Exception innerException)
            : base(message, innerException) { }
    }
}
