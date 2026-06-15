using Microsoft.Win32;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Navigation.Regions;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using ToolKitHMI.Globals;
using ToolKitHMI.Models;
using ToolKitHMI.Services;

namespace ToolKitHMI.ViewModels
{
    /// <summary>
    /// HistoryReplay 页面 ViewModel
    /// 功能：拖拽加载 .h 头文件 → 解析所有 enum 枚举成员 →
    ///       生成 hwa_setoutput(枚举, array[index]); 代码 → 导出 .c 文件
    /// </summary>
    public class HistoryReplayViewModel : BindableBase, INavigationAware, IDestructible
    {
        // ------------------------------------------------------------------ 字段
        private readonly ILogService _log;

        private string _dropHintText = "将 .h 头文件拖拽到此区域";
        private string _loadedFilePath = string.Empty;
        private string _loadedFileName = string.Empty;
        private string _statusText = "就绪 — 请拖入 .h 文件";
        private string _generatedCode = string.Empty;
        private bool _hasFile;
        private bool _hasEnums;
        private string _funcName = "SetOutputs";
        private string _arrayName = "array";

        // ------------------------------------------------------------------ 构造
        public HistoryReplayViewModel(ILogService log)
        {
            _log = log;

            ParseCommand = new DelegateCommand(ExecuteParse, () => HasFile)
                .ObservesProperty(() => HasFile);
            GenerateCommand = new DelegateCommand(ExecuteGenerate, () => HasEnums)
                .ObservesProperty(() => HasEnums);
            SaveCommand = new DelegateCommand(ExecuteSave, () => !string.IsNullOrWhiteSpace(GeneratedCode))
                .ObservesProperty(() => GeneratedCode);
            SelectAllCommand = new DelegateCommand(ExecuteSelectAll);
            DeselectAllCommand = new DelegateCommand(ExecuteDeselectAll);
            BrowseFileCommand = new DelegateCommand(ExecuteBrowseFile);

            _log.Debug($"[{nameof(HistoryReplayViewModel)}] 构造");
        }

        // ------------------------------------------------------------------ 属性

        /// <summary>拖拽区提示文字</summary>
        public string DropHintText
        {
            get => _dropHintText;
            set => SetProperty(ref _dropHintText, value);
        }

        /// <summary>已加载文件完整路径</summary>
        public string LoadedFilePath
        {
            get => _loadedFilePath;
            set => SetProperty(ref _loadedFilePath, value);
        }

        /// <summary>已加载文件名（仅文件名）</summary>
        public string LoadedFileName
        {
            get => _loadedFileName;
            set => SetProperty(ref _loadedFileName, value);
        }

        /// <summary>底部状态文字</summary>
        public string StatusText
        {
            get => _statusText;
            set => SetProperty(ref _statusText, value);
        }

        /// <summary>生成的 .c 文件代码预览</summary>
        public string GeneratedCode
        {
            get => _generatedCode;
            set => SetProperty(ref _generatedCode, value);
        }

        /// <summary>是否已加载文件</summary>
        public bool HasFile
        {
            get => _hasFile;
            set => SetProperty(ref _hasFile, value);
        }

        /// <summary>是否已解析到枚举</summary>
        public bool HasEnums
        {
            get => _hasEnums;
            set => SetProperty(ref _hasEnums, value);
        }

        /// <summary>生成函数名（可编辑）</summary>
        public string FuncName
        {
            get => _funcName;
            set => SetProperty(ref _funcName, value);
        }

        /// <summary>array 变量名（可编辑）</summary>
        public string ArrayName
        {
            get => _arrayName;
            set => SetProperty(ref _arrayName, value);
        }

        /// <summary>解析出的枚举成员列表（DataGrid 数据源）</summary>
        public ObservableCollection<EnumMemberModel> EnumMembers { get; }
            = new ObservableCollection<EnumMemberModel>();

        // ------------------------------------------------------------------ 命令

        public DelegateCommand ParseCommand { get; }
        public DelegateCommand GenerateCommand { get; }
        public DelegateCommand SaveCommand { get; }
        public DelegateCommand SelectAllCommand { get; }
        public DelegateCommand DeselectAllCommand { get; }
        public DelegateCommand BrowseFileCommand { get; }

        // ------------------------------------------------------------------ 公共方法（供 View code-behind 调用）

        /// <summary>从拖拽或浏览器加载文件路径</summary>
        public void LoadFile(string filePath)
        {
            if (!File.Exists(filePath))
            {
                StatusText = $"文件不存在：{filePath}";
                return;
            }

            if (!filePath.EndsWith(".h", StringComparison.OrdinalIgnoreCase))
            {
                StatusText = "仅支持 .h 头文件";
                return;
            }

            LoadedFilePath = filePath;
            LoadedFileName = Path.GetFileName(filePath);
            DropHintText = LoadedFileName;
            HasFile = true;
            StatusText = $"已加载：{LoadedFileName}  —  点击「解析枚举」开始";
            GeneratedCode = string.Empty;
            EnumMembers.Clear();
            HasEnums = false;

            _log.Info($"[HeaderParser] 加载文件：{filePath}");
        }

        // ------------------------------------------------------------------ 私有方法

        private void ExecuteBrowseFile()
        {
            var dlg = new OpenFileDialog
            {
                Title = "选择 C 头文件",
                Filter = "C 头文件 (*.h)|*.h|所有文件 (*.*)|*.*"
            };
            if (dlg.ShowDialog() == true)
                LoadFile(dlg.FileName);
        }

        private void ExecuteParse()
        {
            if (!HasFile) return;

            try
            {
                string source = File.ReadAllText(LoadedFilePath, Encoding.UTF8);
                var members = ParseEnums(source);

                EnumMembers.Clear();
                foreach (var m in members)
                    EnumMembers.Add(m);

                HasEnums = EnumMembers.Count > 0;

                if (HasEnums)
                {
                    StatusText = $"解析完成 — 共找到 {EnumMembers.Count} 个枚举成员，点击「生成代码」";
                    _log.Info($"[HeaderParser] 解析到 {EnumMembers.Count} 个枚举成员");
                }
                else
                {
                    StatusText = "未找到任何 enum 枚举定义，请确认文件内容";
                    _log.Warn($"[HeaderParser] 文件中未发现枚举：{LoadedFilePath}");
                }
            }
            catch (Exception ex)
            {
                StatusText = $"解析失败：{ex.Message}";
                _log.Error($"[HeaderParser] 解析异常：{ex}");
            }
        }

        private void ExecuteGenerate()
        {
            var selected = EnumMembers.Where(m => m.IsSelected).ToList();
            if (selected.Count == 0)
            {
                StatusText = "没有勾选任何枚举成员，请至少勾选一项";
                return;
            }

            string funcName = string.IsNullOrWhiteSpace(FuncName) ? "SetOutputs" : FuncName.Trim();
            string arrName = string.IsNullOrWhiteSpace(ArrayName) ? "array" : ArrayName.Trim();

            var sb = new StringBuilder();
            sb.AppendLine("/**");
            sb.AppendLine($" * Auto-generated by ToolKitHMI HeaderParser");
            sb.AppendLine($" * Source: {LoadedFileName}");
            sb.AppendLine($" * Generated: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine(" */");
            sb.AppendLine();
            sb.AppendLine($"void {funcName}(void)");
            sb.AppendLine("{");

            // 按枚举类型分组，加注释块
            var groups = selected.GroupBy(m => m.EnumTypeName);
            bool first = true;
            foreach (var group in groups)
            {
                if (!first) sb.AppendLine();
                sb.AppendLine($"    /* enum {group.Key} */");
                foreach (var member in group)
                {
                    sb.AppendLine($"    hwa_setoutput({member.MemberName}, {arrName}[{member.GlobalIndex}]);");
                }
                first = false;
            }

            sb.AppendLine("}");

            GeneratedCode = sb.ToString();
            StatusText = $"代码生成完毕 — {selected.Count} 行，点击「保存 .c 文件」导出";
            _log.Info($"[HeaderParser] 生成代码 {selected.Count} 行");
        }

        private void ExecuteSave()
        {
            if (string.IsNullOrWhiteSpace(GeneratedCode)) return;

            string funcName = string.IsNullOrWhiteSpace(FuncName) ? "SetOutputs" : FuncName.Trim();
            string suggest = Path.Combine(
                Path.GetDirectoryName(LoadedFilePath) ?? Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                $"{funcName}.c");

            var dlg = new SaveFileDialog
            {
                Title = "保存生成的 .c 文件",
                Filter = "C 源文件 (*.c)|*.c|所有文件 (*.*)|*.*",
                FileName = suggest
            };

            if (dlg.ShowDialog() == true)
            {
                File.WriteAllText(dlg.FileName, GeneratedCode, new UTF8Encoding(false));
                StatusText = $"已保存：{Path.GetFileName(dlg.FileName)}";
                _log.Info($"[HeaderParser] 保存至：{dlg.FileName}");
            }
        }

        private void ExecuteSelectAll()
        {
            foreach (var m in EnumMembers) m.IsSelected = true;
        }

        private void ExecuteDeselectAll()
        {
            foreach (var m in EnumMembers) m.IsSelected = false;
        }

        // ------------------------------------------------------------------ 核心解析逻辑

        /// <summary>
        /// 从 C 头文件源码中提取所有 enum 块，返回枚举成员列表。
        /// 支持：
        ///  - typedef enum { ... } TypeName;
        ///  - enum TypeName { ... };
        ///  - enum { ... };（匿名枚举）
        ///  - 成员带显式值 MEMBER = 0x10,
        ///  - // 行注释 和 /* 块注释 */ 剥除
        /// </summary>
        private static List<EnumMemberModel> ParseEnums(string source)
        {
            // 1. 去掉行注释 // ... 和块注释 /* ... */
            source = Regex.Replace(source, @"//[^\n]*", " ");
            source = Regex.Replace(source, @"/\*.*?\*/", " ", RegexOptions.Singleline);

            var result = new List<EnumMemberModel>();
            int globalIndex = 0;

            // 2. 匹配枚举块
            //    typedef enum [TagName] { ... } TypedefName;
            //    enum [TagName] { ... };
            var enumBlockPattern = new Regex(
                @"(?:typedef\s+)?enum\s*(?<tag>\w+)?\s*\{(?<body>[^}]*)\}\s*(?<alias>\w+)?\s*;",
                RegexOptions.Singleline | RegexOptions.Compiled);

            foreach (Match blockMatch in enumBlockPattern.Matches(source))
            {
                string tag = blockMatch.Groups["tag"].Value.Trim();
                string alias = blockMatch.Groups["alias"].Value.Trim();
                string body = blockMatch.Groups["body"].Value;

                // 类型名优先用 typedef 别名，其次用 tag，都没有则用 anonymous
                string typeName = !string.IsNullOrEmpty(alias) ? alias
                                : !string.IsNullOrEmpty(tag) ? tag
                                : "anonymous";

                // 3. 按逗号拆分成员，逐一解析
                var memberPattern = new Regex(
                    @"(?<name>[A-Za-z_]\w*)\s*(?:=\s*(?<val>[^,\n]+))?",
                    RegexOptions.Compiled);

                foreach (var segment in body.Split(','))
                {
                    string seg = segment.Trim();
                    if (string.IsNullOrWhiteSpace(seg)) continue;

                    var m = memberPattern.Match(seg);
                    if (!m.Success) continue;

                    string memberName = m.Groups["name"].Value.Trim();
                    string explicitVal = m.Groups["val"].Value.Trim();

                    // 过滤掉 C 关键字和全小写 typedef 名称漏进来的情况
                    if (IsCKeyword(memberName)) continue;

                    result.Add(new EnumMemberModel
                    {
                        EnumTypeName = typeName,
                        MemberName = memberName,
                        ExplicitValue = string.IsNullOrEmpty(explicitVal) ? null : explicitVal,
                        GlobalIndex = globalIndex++,
                        IsSelected = true
                    });
                }
            }

            return result;
        }

        private static readonly HashSet<string> _cKeywords = new(StringComparer.Ordinal)
        {
            "auto","break","case","char","const","continue","default","do","double",
            "else","enum","extern","float","for","goto","if","inline","int","long",
            "register","restrict","return","short","signed","sizeof","static","struct",
            "switch","typedef","union","unsigned","void","volatile","while","NULL",
            "true","false","bool","uint8_t","uint16_t","uint32_t","uint64_t",
            "int8_t","int16_t","int32_t","int64_t","size_t"
        };

        private static bool IsCKeyword(string name) => _cKeywords.Contains(name);

        // ------------------------------------------------------------------ Prism 生命周期

        public void OnNavigatedTo(NavigationContext navigationContext)
            => _log.Info($"[{nameof(HistoryReplayViewModel)}] OnNavigatedTo");

        public bool IsNavigationTarget(NavigationContext navigationContext) => true;

        public void OnNavigatedFrom(NavigationContext navigationContext)
            => _log.Info($"[{nameof(HistoryReplayViewModel)}] OnNavigatedFrom");

        public void Destroy()
        {
            EnumMembers.Clear();
            _log.Warn($"[{nameof(HistoryReplayViewModel)}] Destroy");
        }
    }
}
