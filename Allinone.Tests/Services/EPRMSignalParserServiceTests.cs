using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using FluentAssertions;
using Moq;
using Allinone.Services;
using Allinone.Services.Excel;
using Allinone.Services.Excel.Common;
using Allinone.Tests.TestInfrastructure;
using Xunit;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// EPRMSignalParserService 取消测试（P0-8 修复）。
    /// 验证取消令牌已下沉到解析核心入口——预取消的令牌在方法入口立即抛出
    /// OperationCanceledException（而非只在 Task.Run 调度层生效）。
    /// </summary>
    public class EPRMSignalParserServiceTests
    {
        private readonly Mock<ILogService> _logMock = new(MockBehavior.Loose);
        private readonly Mock<IExcelService> _excelServiceMock = new(MockBehavior.Loose);

        [Fact]
        public void ParseEprmSignalsSync_PreCancelledToken_ThrowsOperationCanceledAtEntry()
        {
            var svc = new EPRMSignalParserService(_logMock.Object, _excelServiceMock.Object);
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            // 反射调用私有同步核心：入口 token.ThrowIfCancellationRequested() 必须立即生效
            // （反射将异常包装为 TargetInvocationException，内部为 OperationCanceledException）
            var act = () => PrivateMethodInvoker.InvokeInstance<List<SignalRecord>>(
                svc, "ParseEprmSignalsSync", "dummy.xlsx", cts.Token);

            act.Should().Throw<TargetInvocationException>()
                .WithInnerException<OperationCanceledException>();
        }
    }
}
