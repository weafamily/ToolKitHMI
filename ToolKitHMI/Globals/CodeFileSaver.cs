using System;
using System.IO;
using System.Text;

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

    /// <summary>
    /// 文本文件保存器（P0-9 修复）。
    /// 封装文件 IO 职责：UTF-8（无 BOM）保存，将常见 IO 异常转换为 <see cref="SaveFileResult"/>，
    /// 命令层只做策略化处理（成功/失败提示 + 日志），不再裸奔。
    /// </summary>
    public static class CodeFileSaver
    {
        /// <summary>
        /// 以 UTF-8（无 BOM）保存文本文件。
        /// </summary>
        /// <param name="filePath">目标文件绝对路径</param>
        /// <param name="content">文本内容</param>
        /// <returns>保存结果（失败时含友好错误信息，不抛异常）</returns>
        public static SaveFileResult SaveTextUtf8(string filePath, string content)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return SaveFileResult.Fail("保存路径不能为空。");
            if (content == null)
                throw new ArgumentNullException(nameof(content));

            try
            {
                File.WriteAllText(filePath, content, new UTF8Encoding(false));
                return SaveFileResult.Ok();
            }
            catch (DirectoryNotFoundException ex)
            {
                return SaveFileResult.Fail($"目标目录不存在：{ex.Message}");
            }
            catch (UnauthorizedAccessException ex)
            {
                return SaveFileResult.Fail($"没有写入权限（文件可能被占用或目录只读）：{ex.Message}");
            }
            catch (IOException ex)
            {
                return SaveFileResult.Fail($"文件写入失败（可能被其他程序占用）：{ex.Message}");
            }
            catch (NotSupportedException ex)
            {
                return SaveFileResult.Fail($"路径格式不支持：{ex.Message}");
            }
            catch (ArgumentException ex)
            {
                return SaveFileResult.Fail($"路径非法：{ex.Message}");
            }
        }
    }
}
