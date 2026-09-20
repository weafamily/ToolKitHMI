using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Allinone.Models.Uds;
using Allinone.Services.Uds.Common;
using Allinone.Services.Uds.Core;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// SessionChangeCollector 测试（P1-12 ①）：请求作用域的会话变更收集——
    /// 记录不发布、Flush 发布、多次记录合并为最终状态、Flush 幂等且不被重入重复发布。
    /// </summary>
    public class SessionChangeCollectorTests
    {
        private static UdsSessionInfo Snapshot(SessionType session) =>
            new UdsSessionInfo { CurrentSession = session };

        [Fact]
        public void Ctor_NullPublish_ThrowsArgumentNullException()
        {
            Action act = () => new SessionChangeCollector(null!);

            act.Should().Throw<ArgumentNullException>();
        }

        [Fact]
        public void Record_NullSnapshot_ThrowsArgumentNullException()
        {
            var collector = new SessionChangeCollector(_ => { });

            Action act = () => collector.Record(null!);

            act.Should().Throw<ArgumentNullException>();
        }

        [Fact]
        public void Flush_WithoutRecord_DoesNotPublish()
        {
            int publishCount = 0;
            var collector = new SessionChangeCollector(_ => publishCount++);

            collector.Flush();

            publishCount.Should().Be(0, "无待发布快照时 Flush 不做任何事");
        }

        [Fact]
        public void Flush_AfterRecord_PublishesRecordedSnapshot()
        {
            var published = new List<SessionType?>();
            var collector = new SessionChangeCollector(info => published.Add(info.CurrentSession));

            collector.Record(Snapshot(SessionType.Extended));
            published.Should().BeEmpty("记录本身不发布——发布必须发生在 Flush（放门后）");

            collector.Flush();

            published.Should().Equal(new SessionType?[] { SessionType.Extended });
        }

        [Fact]
        public void Record_MultipleSnapshots_CoalescesToLastOne()
        {
            var published = new List<SessionType?>();
            var collector = new SessionChangeCollector(info => published.Add(info.CurrentSession));

            collector.Record(Snapshot(SessionType.Extended));
            collector.Record(Snapshot(SessionType.Programming));
            collector.Flush();

            published.Should().Equal(new SessionType?[] { SessionType.Programming },
                "同一请求内的多次变更只发布最终状态（中间态无需通知）");
        }

        [Fact]
        public void Flush_CalledTwice_PublishesOnce()
        {
            int publishCount = 0;
            var collector = new SessionChangeCollector(_ => publishCount++);

            collector.Record(Snapshot(SessionType.Extended));
            collector.Flush();
            collector.Flush();

            publishCount.Should().Be(1, "快照在发布前即被取走，重复 Flush 幂等");
        }

        [Fact]
        public void Flush_ReenteredDuringPublish_DoesNotRepublishSameSnapshot()
        {
            int publishCount = 0;
            SessionChangeCollector? collector = null;
            collector = new SessionChangeCollector(_ =>
            {
                publishCount++;
                collector!.Flush(); // 订阅者同步重入
            });

            collector.Record(Snapshot(SessionType.Extended));
            collector.Flush();

            publishCount.Should().Be(1, "重入 Flush 不会重复发布同一快照（先取走再发布）");
        }

        [Fact]
        public async Task Record_FromMultipleThreads_FlushPublishesExactlyOnce()
        {
            int publishCount = 0;
            var collector = new SessionChangeCollector(_ => Interlocked.Increment(ref publishCount));

            var writers = new Task[4];
            for (int i = 0; i < writers.Length; i++)
            {
                writers[i] = Task.Run(() =>
                {
                    for (int n = 0; n < 100; n++) collector.Record(Snapshot(SessionType.Extended));
                });
            }

            await Task.WhenAll(writers);
            collector.Flush();
            collector.Flush();

            publishCount.Should().Be(1, "跨执行流并发记录后只发布一次最终快照");
        }
    }
}