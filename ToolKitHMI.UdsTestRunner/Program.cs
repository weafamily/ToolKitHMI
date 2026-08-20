using ToolKitHMI.UdsTestRunner;

namespace ToolKitHMI.UdsTestRunner
{
    internal static class Program
    {
        /// <summary>ISO 模式默认过滤器：合规测试 + 被条款映射引用的既有测试类。</summary>
        private const string IsoDefaultFilter =
            "FullyQualifiedName~UdsIso14229|FullyQualifiedName~UdsProtocolStackTests|FullyQualifiedName~UdsSessionStateMachineTests";

        public static async Task<int> Main(string[] args)
        {
            var options = CommandLineOptions.Parse(args);
            try
            {
                var repoRoot = LocateRepoRoot();
                var isIsoMode = string.Equals(options.Mode, "iso", StringComparison.OrdinalIgnoreCase);

                var filter = options.Filter ?? (isIsoMode ? IsoDefaultFilter : "FullyQualifiedName~UdsTool");

                var trxPath = options.TrxPath;
                if (trxPath is null)
                {
                    var orchestrator = new TestRunOrchestrator(repoRoot, filter);
                    trxPath = await orchestrator.RunAsync();
                }

                var run = TrxReportParser.Parse(trxPath);

                var specPath = options.SpecPath
                    ?? Path.Combine(repoRoot, "docs",
                        isIsoMode ? Path.Combine("uds", "ISO14229-ComplianceTestDesign.md")
                                   : Path.Combine("views", "UdsToolView-View.md"));
                var mapPath = options.AcMapPath
                    ?? Path.Combine(AppContext.BaseDirectory, isIsoMode ? "iso14229-clause-map.json" : "ac-map.json");
                var matcher = (IPointIdMatcher)(isIsoMode ? new Iso14229PointIdMatcher() : new AcPointIdMatcher());
                var coverage = CoverageCalculator.Calculate(run, mapPath, specPath, matcher);

                var title = options.Title ?? (isIsoMode ? "UdsIso14229" : "UdsToolView");
                var sheetName = options.Sheet ?? (isIsoMode ? "条款覆盖" : "AC覆盖");
                var linkLabel = isIsoMode ? "关联条款" : "关联AC";

                var outDir = options.OutDir ?? Path.Combine(repoRoot, "TestReports");
                Directory.CreateDirectory(outDir);
                var reportPath = Path.Combine(outDir, $"{title}_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx");
                ExcelReportWriter.Write(reportPath, run, coverage, title, sheetName, linkLabel, filter, trxPath);

                ConsoleReporter.Print(run, coverage, reportPath, sheetName);
                return run.Counters.Failed + run.Counters.Error > 0 ? 1 : 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"测试运行器失败: {ex.Message}");
                return 2;
            }
        }

        private static string LocateRepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "ToolKitHMI.sln")))
                {
                    return dir.FullName;
                }

                dir = dir.Parent;
            }

            throw new DirectoryNotFoundException("未找到 ToolKitHMI.sln：请确认运行目录在仓库内部。");
        }
    }

    internal sealed record CommandLineOptions(
        string? TrxPath, string? Filter, string? OutDir, string? SpecPath, string? AcMapPath,
        string Mode, string? Title, string? Sheet)
    {
        public static CommandLineOptions Parse(string[] args)
        {
            string? trx = null;
            string? filter = null;
            string? outDir = null;
            string? spec = null;
            string? acMap = null;
            var mode = "ac";
            string? title = null;
            string? sheet = null;

            for (var i = 0; i < args.Length; i++)
            {
                var next = i + 1 < args.Length ? args[i + 1] : null;
                switch (args[i])
                {
                    case "--trx": trx = RequireValue(args, ref i, next, "--trx"); break;
                    case "--filter": filter = RequireValue(args, ref i, next, "--filter"); break;
                    case "--out": outDir = RequireValue(args, ref i, next, "--out"); break;
                    case "--spec": spec = RequireValue(args, ref i, next, "--spec"); break;
                    case "--ac-map": acMap = RequireValue(args, ref i, next, "--ac-map"); break;
                    case "--mode": mode = RequireValue(args, ref i, next, "--mode").ToLowerInvariant(); break;
                    case "--title": title = RequireValue(args, ref i, next, "--title"); break;
                    case "--sheet": sheet = RequireValue(args, ref i, next, "--sheet"); break;
                    case "--help" or "-h": PrintUsage(); Environment.Exit(0); break;
                    default: throw new ArgumentException($"未知参数: {args[i]}（--help 查看用法）");
                }
            }

            if (mode is not ("ac" or "iso"))
            {
                throw new ArgumentException($"--mode 仅支持 ac|iso，收到: {mode}");
            }

            return new CommandLineOptions(trx, filter, outDir, spec, acMap, mode, title, sheet);
        }

        private static string RequireValue(string[] args, ref int index, string? next, string name)
        {
            if (next is null || next.StartsWith("--"))
            {
                throw new ArgumentException($"参数 {name} 缺少值");
            }

            index++;
            return next;
        }

        private static void PrintUsage()
        {
            Console.WriteLine("""
                ToolKitHMI.UdsTestRunner —— 自动化测试与 Excel 报告生成器（UdsToolView / ISO 14229 合规）

                用法:
                  ToolKitHMI.UdsTestRunner [选项]

                模式:
                  --mode ac        AC 验收点模式（默认）：
                                    过滤器 FullyQualifiedName~UdsTool，映射 ac-map.json，
                                    规格 docs/views/UdsToolView-View.md，报告 UdsToolView_*.xlsx
                  --mode iso       ISO 14229 条款模式：
                                    过滤器 ~UdsIso14229|~UdsProtocolStackTests|~UdsSessionStateMachineTests，
                                    映射 iso14229-clause-map.json，
                                    规格 docs/uds/ISO14229-ComplianceTestDesign.md，报告 UdsIso14229_*.xlsx

                选项:
                  --trx <path>     解析已有 TRX 文件（跳过 dotnet test）
                  --filter <expr>  覆盖默认测试过滤器
                  --out <dir>      报告输出目录（默认: <仓库根>/TestReports）
                  --spec <path>    规格文档路径（提供标题来源）
                  --ac-map <path>  映射 JSON 路径（覆盖默认映射文件）
                  --title <名称>   报告标题与文件名前缀
                  --sheet <名称>   覆盖工作表名称（默认: AC覆盖 / 条款覆盖）

                说明:
                  不带 --trx 时，运行器内部执行 dotnet test（--logger trx）后解析结果；
                  无论用例是否失败都会生成 Excel 报告；有失败时退出码为 1。
                """);
        }
    }
}
