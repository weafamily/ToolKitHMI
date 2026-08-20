using System.Diagnostics;

namespace ToolKitHMI.UdsTestRunner
{
    /// <summary>
    /// 执行 dotnet test（TRX 日志），stdout/stderr 继承当前控制台，
    /// 不通过管道捕获子进程输出（避免与受限执行环境冲突）。
    /// </summary>
    public sealed class TestRunOrchestrator
    {
        private const string TrxFileName = "UdsToolView.trx";

        private readonly string _repoRoot;
        private readonly string _filter;

        public TestRunOrchestrator(string repoRoot, string filter)
        {
            _repoRoot = repoRoot ?? throw new ArgumentNullException(nameof(repoRoot));
            _filter = filter ?? throw new ArgumentNullException(nameof(filter));
        }

        public async Task<string> RunAsync()
        {
            var trxDir = Path.Combine(_repoRoot, "TestReports", "trx");
            Directory.CreateDirectory(trxDir);
            var trxPath = Path.Combine(trxDir, TrxFileName);
            if (File.Exists(trxPath))
            {
                File.Delete(trxPath);
            }

            var testProject = Path.Combine(_repoRoot, "ToolKitHMI.Tests", "ToolKitHMI.Tests.csproj");

            var startInfo = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = _repoRoot,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add("test");
            startInfo.ArgumentList.Add(testProject);
            if (!string.IsNullOrEmpty(_filter))
            {
                startInfo.ArgumentList.Add("--filter");
                startInfo.ArgumentList.Add(_filter);
            }
            startInfo.ArgumentList.Add("--logger");
            startInfo.ArgumentList.Add($"trx;LogFileName={TrxFileName}");
            startInfo.ArgumentList.Add("--results-directory");
            startInfo.ArgumentList.Add(trxDir);

            Console.WriteLine($"[UdsTestRunner] 执行: dotnet test --filter \"{_filter}\" ...");
            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("无法启动 dotnet 进程，请确认 dotnet 已安装并在 PATH 中。");

            await process.WaitForExitAsync();

            if (!File.Exists(trxPath))
            {
                throw new FileNotFoundException(
                    $"dotnet test 已结束（退出码 {process.ExitCode}）但未生成 TRX 文件", trxPath);
            }

            return trxPath;
        }
    }
}
