using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;

namespace Allinone.Globals
{
    /// <summary>
    /// 基于 WPF <see cref="Clipboard"/> 的默认实现。
    /// 必须在 STA（UI）线程调用；剪贴板被占用或线程模型不匹配时返回失败语义而不是抛出。
    /// </summary>
    public sealed class SystemClipboardService : IClipboardService
    {
        /// <summary>无状态默认实例。</summary>
        public static SystemClipboardService Instance { get; } = new();

        /// <inheritdoc />
        public bool ContainsText()
        {
            try
            {
                return Clipboard.ContainsText();
            }
            catch (COMException)
            {
                return false;
            }
            catch (ThreadStateException)
            {
                return false;
            }
        }

        /// <inheritdoc />
        public string GetText()
        {
            try
            {
                return Clipboard.GetText();
            }
            catch (COMException)
            {
                return string.Empty;
            }
            catch (ThreadStateException)
            {
                return string.Empty;
            }
        }
    }
}
