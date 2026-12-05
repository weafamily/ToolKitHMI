namespace Allinone.Globals
{
    /// <summary>
    /// 剪贴板访问抽象：隔离 WPF <see cref="System.Windows.Clipboard"/> 静态 API，
    /// 便于行为层测试注入替身，并在剪贴板不可用时提供稳定的失败语义。
    /// </summary>
    public interface IClipboardService
    {
        /// <summary>剪贴板是否包含文本。</summary>
        bool ContainsText();

        /// <summary>读取剪贴板文本；不可用时返回空字符串。</summary>
        string GetText();
    }
}
