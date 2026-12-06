using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Allinone.Services.Uds.Abstractions;
using Xunit.Sdk;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 0x31 requestRoutineResults（子功能 0x03）轮询器。
    ///
    /// ISO 14229-1 的异步例程：ECU 在例程未完成时可返回 NRC 0x21（busyRepeatRequest）
    /// 或 0x22（conditionsNotCorrect），完成后的查询返回正响应；NRC 0x78 由协议栈
    /// 内部按 P2* 等待处理，不会出现在这里的查询结果中。
    /// </summary>
    internal static class RoutineResultPoller
    {
        /// <summary>
        /// 反复执行查询，直到正响应或超时；忙 NRC 重试，其他 NRC 立即失败。
        /// </summary>
        /// <param name="query">单次 0x31 0x03 查询</param>
        /// <param name="intervalMs">重试间隔（毫秒）</param>
        /// <param name="timeoutMs">总超时（毫秒，自首次查询起算）</param>
        /// <param name="stepName">失败信息中的步骤名</param>
        public static async Task PollAsync(
            Func<Task<UdsServiceResult>> query,
            int intervalMs,
            int timeoutMs,
            string stepName = "0x31 0x03")
        {
            if (intervalMs <= 0) throw new ArgumentOutOfRangeException(nameof(intervalMs));
            if (timeoutMs < intervalMs) throw new ArgumentOutOfRangeException(nameof(timeoutMs));

            var stopwatch = Stopwatch.StartNew();
            while (true)
            {
                var result = await query();
                if (result.Success) return;

                if (result.NrcCode is not (0x21 or 0x22))
                {
                    string nrc = result.NrcCode.HasValue
                        ? $"0x{result.NrcCode.Value:X2} {result.NrcDescription}"
                        : "-";
                    throw new XunitException(
                        $"{stepName} 失败：NRC={nrc}；ValidationError={result.ValidationError ?? "-"}；" +
                        $"TransportError={result.TransportError ?? "-"}");
                }

                if (stopwatch.ElapsedMilliseconds >= timeoutMs)
                {
                    throw new XunitException(
                        $"{stepName} 轮询超时（{timeoutMs}ms）：例程仍未完成，" +
                        $"最后 NRC=0x{result.NrcCode!.Value:X2} {result.NrcDescription}。");
                }

                await Task.Delay(intervalMs);
            }
        }
    }
}
