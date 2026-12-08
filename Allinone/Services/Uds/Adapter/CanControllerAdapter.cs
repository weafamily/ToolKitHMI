using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Globals;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Uds.Common;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Services.Uds.Adapter
{
    /// <summary>
    /// <b>适配器模式 (Adapter Pattern)</b> — CAN 控制器适配器。
    /// 
    /// 将项目现有的 <c>ICanServiceManager</c> 适配为 <see cref="ICanControllerAdapter"/> 标准接口。
    /// 接收侧通过 Manager 的观察者模式订阅报文，
    /// 使用 TaskCompletionSource 将其转换为 async/await 模型。
    /// 
    /// 修复 P0：AsyncReceive 从占位实现改为基于观察者模式的实时 CAN 接收。
    /// 接收注册与超时计时解耦由 <see cref="BeginReceive"/> + <see cref="ICanReceiveHandle.AsyncWait"/>
    /// 提供（消除「帧已上总线但等待者尚未注册」导致的响应早到丢帧）。
    /// </summary>
    public class CanControllerAdapter : ICanControllerAdapter, ICanMessageObserver, IDisposable
    {
        private readonly ICanServiceManager _canManager;
        private readonly ILogService? _log;
        private int _channel = -1;
        private uint _txId;
        private uint _rxId;
        private volatile bool _isOpen;
        private volatile bool _observerRegistered;
        private volatile bool _disposed;
        private UdsConnectionConfig? _connectionConfig;

        // 按 CAN ID 分组的待接收任务队列，支持同 ID 并发接收（如 TesterPresent + 诊断请求并行）
        private readonly ConcurrentDictionary<uint, ConcurrentQueue<PendingReceiver>> _pendingQueues = new();

        // ★ 帧缓存：当 ECU 不等待 FC 就发送 CF 帧时，CF 帧可能在 receiver 注册前到达。
        //    缓存这些帧，让后续的 AsyncReceive 可以立即取回，避免丢帧。
        //    每个 CAN ID 缓存最近 N 帧，超过 2 秒自动过期。
        private readonly ConcurrentDictionary<uint, ConcurrentQueue<(byte[] data, long timestamp)>> _frameBuffer = new();
        private const int MaxBufferedFramesPerId = 16;
        private const long FrameBufferTtlTicks = 2_000; // 2 秒（ms）

        // ★ 接收注册与收帧投递的临界区：使「查缓存 + 等待者入队」与「取等待者 / 写缓存」成为原子决策，
        //    消除帧在注册窗口内到达时被缓存却无人唤醒的竞态（典型场景：FF 发出后 ECU 在同一毫秒回 FC，
        //    等待者尚未入队 → FC 被缓存 → N_Bs 超时 → 重发 FF）。
        private readonly object _rxSync = new object();

        public bool IsOpen => _isOpen && !_disposed;
        public uint TxId => _txId;
        public uint RxId => _rxId;

        private bool UseCanFd => _connectionConfig?.FdFrame ?? false;
        private bool BitRateSwitch => _connectionConfig?.FdBrs ?? false;

        /// <summary>
        /// 修复 P1-13：CAN 通道错误/断开事件，通知上层协议栈触发 StackError。
        /// kind 标注错误类别（通道生命周期 vs 诊断执行相关），供呈现层路由。
        /// </summary>
        public event Action<string, Exception?, UdsErrorKind>? ErrorOccurred;

        string ICanMessageObserver.ObserverId => $"UdsAdapter_Ch{_channel}";

        public CanControllerAdapter(ICanServiceManager canManager, ILogService? log = null)
        {
            _canManager = canManager ?? throw new ArgumentNullException(nameof(canManager));
            _log = log;
        }

        private void LogDebug(string message) => _log?.Debug(message);

        public void Open(int channelIndex, uint txId, uint rxId, bool useCanFd = false, bool bitRateSwitch = false)
        {
            _connectionConfig = new UdsConnectionConfig { FdFrame = useCanFd, FdBrs = bitRateSwitch };
            OpenInternal(channelIndex, txId, rxId);
        }

        public void Open(int channelIndex, uint txId, uint rxId, UdsConnectionConfig config)
        {
            _connectionConfig = config ?? throw new ArgumentNullException(nameof(config));
            OpenInternal(channelIndex, txId, rxId);
        }

        private void OpenInternal(int channelIndex, uint txId, uint rxId)
        {
            ThrowIfDisposed();
            _channel = channelIndex;
            _txId = txId;
            _rxId = rxId;
            _isOpen = true;

            // 注册观察者以接收 CAN 报文
            if (!_observerRegistered)
            {
                _canManager.AttachObserver(this);
                _observerRegistered = true;
            }
            _log?.Info($"[Adapter] CAN 适配器已打开 Ch={channelIndex} TX=0x{txId:X} RX=0x{rxId:X}" +
                       (UseCanFd ? $" FD BRS={BitRateSwitch}" : ""));
        }

        public void Close()
        {
            _isOpen = false;
            _channel = -1;

            // 取消所有待接收任务
            // ★ 与 BeginReceive / OnMessageReceived 的队列操作使用同一临界区：
            //    Close 会与「入队后二次查缓存失败需撤销等待者」等路径并发访问同一等待队列，
            //    不加锁会出现「一方已 Dispose CTS、另一方仍 Cancel」的 ObjectDisposedException。
            lock (_rxSync)
            {
                foreach (var kvp in _pendingQueues)
                {
                    while (kvp.Value.TryDequeue(out var pr))
                    {
                        // ★ 主动完成在途接收：让等待该 receiver 的 AsyncWait 立即返回，
                        //    而不是继续等到自身的 P2/N_Bs 超时（否则关闭后请求要空等一轮超时）。
                        //    已完成（已投递/已超时）的 TCS 会返回 false，忽略即可。
                        pr.Tcs.TrySetException(new OperationCanceledException(
                            $"接收已中止：连接已关闭 CAN ID=0x{_rxId:X}"));

                        // 释放路径：CTS 可能已被超时回调 / 投递路径并发释放，忽略重复释放异常
                        try
                        {
                            pr.Cts?.Cancel();
                            pr.Cts?.Dispose();
                        }
                        catch (ObjectDisposedException) { }
                    }
                }
                _pendingQueues.Clear();
            }

            // 注销观察者
            if (_observerRegistered)
            {
                try { _canManager.DetachObserver(this); }
                catch (Exception ex)
                {
                    // 释放路径不外抛：致命异常仍向上传播（AGENTS §5.2），其余记日志（§5.2.1-1）
                    if (FatalExceptionClassifier.IsFatal(ex)) throw;
                    _log?.Debug($"[Adapter] 注销观察者失败（Close 释放路径）: {ex.Message}");
                }
                _observerRegistered = false;
            }
        }

        /// <summary>清空指定 CAN ID 的帧缓存</summary>
        public void ClearFrameBuffer(uint canId)
        {
            if (_frameBuffer.TryRemove(canId, out var buf))
            {
                while (buf.TryDequeue(out _)) { }
                LogDebug($"[Adapter] 清空帧缓存 CAN ID=0x{canId:X}");
            }
        }

        /// <summary>
        /// 清理指定 CAN ID 待接收队列中已超时/取消的接收器。
        /// 超时后的 PendingReceiver 残留（IsCancelled=true）会导致队列持续积累，
        /// 干扰后续请求的响应投递，故在每次发送新请求前主动清理。
        /// </summary>
        public void ClearPendingReceivers(uint canId)
        {
            if (!_pendingQueues.TryGetValue(canId, out var queue))
                return;

            // 与 BeginReceive / OnMessageReceived 的队列操作互斥，避免清理时刚好有等待者入队被丢弃
            lock (_rxSync)
            {
                var valid = new List<PendingReceiver>();
                while (queue.TryDequeue(out var r))
                {
                    if (r.IsCancelled)
                    {
                        // CTS 已被并发释放则忽略（AGENTS §5.2.1-1 释放路径）
                        try { r.Cts.Dispose(); } catch (ObjectDisposedException) { }
                    }
                    else
                    {
                        valid.Add(r);
                    }
                }
                foreach (var r in valid)
                    queue.Enqueue(r);
            }
        }

        /// <summary>
        /// 最近一次 UDS 发送的投递语义（P2-3）：
        /// <see cref="CanTxDelivery.BusAck"/> = 驱动确认已收到总线 ACK；
        /// <see cref="CanTxDelivery.Queued"/> = 驱动不支持/未确认 ACK（如 TOSUN）。
        /// </summary>
        public CanTxDelivery LastTxDelivery { get; private set; }

        public async Task AsyncSend(uint canId, byte[] data, bool isExtended, bool isCanFd = false, bool bitRateSwitch = false, CancellationToken ct = default)
        {
            ThrowIfNotOpen();
            // 按帧决定 CAN FD 模式: 参数 isCanFd 完全覆盖全局 _useCanFd
            //   isCanFd=false → 强制经典 CAN（即使全局 _useCanFd=true）
            //   isCanFd=true  → 使用 CAN FD
            bool effectiveCanFd = isCanFd;
            int maxLen = effectiveCanFd ? 64 : 8;
            if (data.Length > maxLen) throw new ArgumentException($"CAN 帧数据最多 {maxLen} 字节");

            // ★ 经典 CAN 帧必须填充到 8 字节 (ISO 15765-2 要求)
            //   ECU 期望完整的 8 字节帧，DLC < 8 会导致不响应
            if (!effectiveCanFd && data.Length < 8)
            {
                var padded = new byte[8];
                Array.Copy(data, 0, padded, 0, data.Length);
                data = padded;
            }

            // ★ CAN FD 帧必须填充到有效 DLC (ISO 15765-2:2016 §8.2)
            //   有效 DLC: 0-8, 12, 16, 20, 24, 32, 48, 64
            //   未填充到有效 DLC 的帧（如 36 字节）会被 CAN 控制器截断或拒绝，
            //   导致 ECU 收不到完整数据从而不响应（典型场景: 0x27 02 SendKey 34B → 36B escape 帧）。
            //   ISO-TP 编码器已按合法长度补齐，此处为兜底（覆盖非编码器来源的帧），
            //   填充字节取 UdsTiming.CanFdPaddingByte。
            if (effectiveCanFd && data.Length > 8)
            {
                int validDlc = UdsTiming.GetValidCanFdLength(data.Length);
                if (validDlc != data.Length)
                {
                    var padded = new byte[validDlc];
                    Array.Copy(data, 0, padded, 0, data.Length);
                    for (int i = data.Length; i < validDlc; i++)
                        padded[i] = UdsTiming.CanFdPaddingByte;
                    data = padded;
                }
            }

            bool effectiveBrs = effectiveCanFd && bitRateSwitch;
            // 扩展标志必须显式透传：驱动层已不再按 Id > 0x7FF 推断，
            // 漏传会让 29 位 ID 帧被当作标准帧下发（Kvaser 直接 canERR_PARAM，TOSUN 发错帧格式）。
            // 超时语义不明确（可能已入硬件队列、仅确认超时）：诊断请求非幂等，
            // 禁止驱动层自动重发，避免同一请求重复上总线触发 ECU 副作用。
            var msg = new CanMessage(0, (byte)_channel, canId, data, CanDirectionType.Tx,
                effectiveCanFd ? CanFrameFormat.CANFD : CanFrameFormat.CAN,
                isCanFd: effectiveCanFd, bitRateSwitch: effectiveBrs, isExtended: isExtended,
                allowTimeoutRetry: false);
            LogDebug($"[Adapter] TX CAN ID=0x{canId:X} [{data.Length}字节]" +
                        (effectiveCanFd ? " FD" : "") + (effectiveBrs ? " BRS" : "") +
                        (isExtended ? " EXT" : "") +
                        $" {BitConverter.ToString(data).Replace("-", " ")}");
            // P1-5：UDS 请求走高优先级保留通道，避免被周期帧洪峰按 DropOldest 淘汰
            // P2-3：改用详细结果接口——请求总线 ACK（驱动不支持时降级 Queued），
            // 并把失败分类（未连接/队列满/超时/BusOff…）带回 UDS 层，而不是只拿一个 bool。
            var result = await _canManager.AsyncSendFrame(msg, CanSendOptions.HighPriorityWithAck(), ct);
            LastTxDelivery = result.Delivery;
            if (!result.IsSuccess)
            {
                // 只听模式：不是硬件/队列故障，而是策略性禁发——抛出专用异常让上层立即停止重试
                if (_canManager.IsListenOnly((int)_channel))
                    throw new CanWriteSuppressedException(
                        $"只听模式(ListenOnly)下禁止发送 UDS 报文 (ID=0x{canId:X})");

                string reason = result.Status switch
                {
                    CanSendStatus.NotConnected => "通道未连接或正在关闭",
                    CanSendStatus.NotSupported => "当前驱动不支持该发送方式",
                    CanSendStatus.QueueFull => "高优先级发送队列已满（可重试）",
                    CanSendStatus.QueueEvicted => "发送条目在排队期间被淘汰",
                    CanSendStatus.QueueClosed => "发送队列已关闭",
                    CanSendStatus.Timeout => "驱动发送超时（未收到总线 ACK）",
                    CanSendStatus.ArbitrationLost => "仲裁丢失",
                    CanSendStatus.BusOff => "控制器 BusOff，无法发送",
                    CanSendStatus.InvalidFrame => "帧参数非法",
                    _ => "驱动发送失败",
                };
                string detailSuffix = string.IsNullOrEmpty(result.Detail) ? string.Empty : $"；{result.Detail}";
                var errorMsg = $"UDS 发送失败：{reason}{detailSuffix} (ID=0x{canId:X}, {result.Status})";
                _log?.Error($"[Adapter] {errorMsg}");
                ErrorOccurred?.Invoke(errorMsg, null, UdsErrorKind.DiagnosticError);
                throw result.Exception is { } inner
                    ? new CanServiceException(errorMsg, inner, sendStatus: result.Status)
                    : new CanServiceException(errorMsg, sendStatus: result.Status);
            }

            if (_log?.IsDebugEnabled == true)
                _log.Debug($"[Adapter] TX 完成 ID=0x{canId:X} delivery={result.Delivery}");
        }

        public async Task<byte[]> AsyncReceive(uint canId, int timeoutMs, CancellationToken ct = default)
        {
            using var handle = BeginReceive(canId, ct);
            return await handle.AsyncWait(timeoutMs, ct);
        }

        /// <summary>
        /// 注册接收等待者（不启动超时计时）— 供发送请求前调用，消除响应早到竞态。
        /// 语义与 <see cref="AsyncReceive"/> 的前半段一致：先查帧缓存，未命中则把等待者入队；
        /// 超时计时推迟到句柄的 AsyncWait 调用时起算。
        /// </summary>
        public ICanReceiveHandle BeginReceive(uint canId, CancellationToken ct = default)
        {
            ThrowIfNotOpen();

            // 先建队列，保证随后的收帧投递路径（OnMessageReceived）能看到该 CAN ID 的等待队列
            var queue = _pendingQueues.GetOrAdd(canId, _ => new ConcurrentQueue<PendingReceiver>());

            // ★ 与 OnMessageReceived 的「投递 / 缓存」决策互斥，避免竞态：
            //    帧若在「查缓存」与「入队」之间到达，会被收帧路径判定为无人等待而写入缓存；
            //    入队后二次检查缓存即可把它取回，无需等到 N_Bs 超时重发。
            byte[]? buffered = null;
            long bufferedAge = 0;
            int expiredDropped = 0;
            PendingReceiver? receiver = null;

            lock (_rxSync)
            {
                // 1) 先检查帧缓存：如果之前有未消费的帧（如 ECU 不等 FC 就发 CF），立即返回
                if (!TryTakeBufferedFrame(canId, out var cached, out var age, out expiredDropped))
                {
                    var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    receiver = new PendingReceiver(tcs, cts);

                    // 2) 入队到对应 CAN ID 的等待队列（支持同 ID 并发接收）
                    queue.Enqueue(receiver);

                    // 3) 入队后二次检查：帧可能恰好落在步骤 1) 与 2) 之间并被缓存，
                    //    此时撤销刚入队的等待者，直接返回缓存帧
                    if (TryTakeBufferedFrame(canId, out cached, out age, out var expired))

                    {
                        RemoveReceiver(queue, receiver);
                        receiver.Cts.Dispose();
                        buffered = cached;
                        bufferedAge = age;
                        receiver = null;
                        expiredDropped += expired;
                    }
                    else
                    {
                        expiredDropped += expired;
                    }
                }
                else
                {
                    buffered = cached;
                    bufferedAge = age;
                }
            }

            // ★ 日志在临界区外输出，避免日志落盘时阻塞等待同一把锁的 CAN 接收回调线程
            if (expiredDropped > 0)
                LogDebug($"[Adapter] 丢弃过期缓存帧 CAN ID=0x{canId:X} count={expiredDropped}");

            if (buffered != null)
            {
                int dumpLen = Math.Min(buffered.Length, 20);
                string hexDump = BitConverter.ToString(buffered, 0, dumpLen).Replace("-", " ");
                LogDebug($"[Adapter] RX(buffered) CAN ID=0x{canId:X} [{buffered.Length}字节] [{hexDump}{(buffered.Length > 20 ? "..." : "")}] age={bufferedAge}ms");
                return new PendingReceiveHandle(canId, buffered, null, ct);
            }

            return new PendingReceiveHandle(canId, null, receiver!, ct);
        }

        /// <summary>
        /// 从帧缓存取出指定 CAN ID 的有效帧（TTL 内）。调用方必须持有 <see cref="_rxSync"/>。
        /// 该方法只做数据结构操作、不输出日志，避免持锁期间执行日志 IO。
        /// </summary>
        private bool TryTakeBufferedFrame(uint canId, out byte[] data, out long ageMs, out int expiredDropped)
        {
            data = Array.Empty<byte>();
            ageMs = 0;
            expiredDropped = 0;
            if (!_frameBuffer.TryGetValue(canId, out var buffer))
                return false;

            while (buffer.TryDequeue(out var cached))
            {
                long age = Environment.TickCount64 - cached.timestamp;
                if (age >= FrameBufferTtlTicks)
                {
                    // 过期帧丢弃，继续尝试下一帧
                    expiredDropped++;
                    continue;
                }

                data = cached.data;
                ageMs = age;
                return true;
            }
            return false;
        }

        /// <summary>
        /// 从等待队列中移除指定等待者（保持其余等待者的相对顺序）。调用方必须持有 <see cref="_rxSync"/>。
        /// </summary>
        private static void RemoveReceiver(ConcurrentQueue<PendingReceiver> queue, PendingReceiver target)
        {
            var keep = new List<PendingReceiver>();
            while (queue.TryDequeue(out var r))
            {
                if (r != target) keep.Add(r);
            }
            foreach (var r in keep)
                queue.Enqueue(r);
        }

        #region ICanMessageObserver 实现 — 观察者模式获取 CAN 响应

        void ICanMessageObserver.OnMessageReceived(object sender, CanMessage message)
        {
            if (!_isOpen || _disposed) return;

            // 只处理接收方向的报文，且匹配当前通道
            if (message.Direction != CanDirectionType.Rx) return;
            if (_channel >= 0 && message.Channel != _channel) return;

            var canId = message.Id;

            // ★ 入口全量日志（DEBUG 级），不漏任何帧；P1-7：仅在 Debug 启用时插值，热路径零额外分配。
            if (_log?.IsDebugEnabled == true)
                _log.Debug($"[Adapter] ◉ RX Ch={message.Channel} ID=0x{canId:X} len={message.DataLength}" +
                           (message.IsCanFd ? " FD" : "") + (message.BitRateSwitch ? " BRS" : ""));

            // 从队列中取出第一个未取消的等待者
            if (!_pendingQueues.TryGetValue(canId, out var queue))
            {
                // 收的是非目标 ID 的帧（可能 ECU 在其他 ID 响应），定期采样诊断
                if (canId == _rxId)
                    _log?.Warn($"[Adapter] ⚠ 收到目标 RxId=0x{canId:X} 的帧，但没有等待中的请求！");
                else
                    LogDebug($"[Adapter] 帧 ID=0x{canId:X} 无队列 (rxId=0x{_rxId:X})，丢弃");
                return;
            }

            // ★ 诊断日志：输出队列状态（P1-7：仅 Debug 启用时构造）
            if (_log?.IsDebugEnabled == true)
                _log.Debug($"[Adapter] 帧 ID=0x{canId:X} 队列状态: queueCount={queue.Count} rxId=0x{_rxId:X}");

            // 提取数据：P1-3 零拷贝——CanMessage.Data 构造后只读，预留诊断接收者直接引用，
            // 不再每帧复制（DataLength 即 Data.Length）。
            var data = message.DataArray;

            // P1-11 ①：帧只投递给"到达时排队最前且仍有效"的等待者——
            // 前端已过期（超时/取消）说明本帧是上一请求的迟到帧，必须丢弃，
            // 不得级联投递给队列中下一个 receiver（防止跨请求响应污染）。
            // ★ 与 BeginReceive 的「查缓存 + 入队」使用同一临界区，保证投递/缓存决策
            //    不会落在注册窗口内（否则帧会被缓存却无人唤醒，导致 FC 等满 N_Bs 后重发 FF）。
            PendingReceiver? receiver = null;
            bool droppedAsLate = false;
            int bufferedCount = 0;

            lock (_rxSync)
            {
                bool cleanedExpired = false;
                while (queue.TryPeek(out var front) && (front.IsCancelled || front.Tcs.Task.IsCompleted))
                {
                    queue.TryDequeue(out _);
                    front.Cts.Dispose();
                    cleanedExpired = true;
                }

                if (cleanedExpired)
                {
                    CleanupCancelledReceivers(queue);
                    droppedAsLate = true;
                }
                else if (queue.TryDequeue(out var pending))
                {
                    receiver = pending;
                    if (pending.IsCancelled || pending.Tcs.Task.IsCompleted || !pending.Tcs.TrySetResult(data))
                    {
                        // 投递瞬间过期：本帧为迟到帧，丢弃
                        pending.Cts.Dispose();
                        CleanupCancelledReceivers(queue);
                        droppedAsLate = true;
                        receiver = null;
                    }
                    else
                    {
                        pending.Cts.Dispose();
                        // M-24 修复：清理队列中残留的已取消 receiver，防止无界增长
                        CleanupCancelledReceivers(queue);
                    }
                }
                else
                {
                    // M-24 修复：若队列中没有有效 receiver，也清理一次已取消的
                    CleanupCancelledReceivers(queue);

                    // ★ 没有等待中的 receiver — 缓存帧，防止 ECU 不等 FC 就发 CF 时丢帧
                    //    不检查 canId == _rxId，因为 _rxId 可能在某些场景下未正确设置。
                    //    只要 _pendingQueues 中有此 canId 的条目（说明有人调过 AsyncReceive），就缓存。
                    var buf = _frameBuffer.GetOrAdd(canId, _ => new ConcurrentQueue<(byte[], long)>());
                    while (buf.Count >= MaxBufferedFramesPerId)
                        buf.TryDequeue(out _);
                    buf.Enqueue((data, Environment.TickCount64));
                    bufferedCount = buf.Count;
                }
            }

            if (droppedAsLate)
            {
                _log?.Warn($"[Adapter] 丢弃迟到帧 CAN ID=0x{canId:X}（前端等待者已超时/取消，防跨请求污染）");
                return;
            }

            if (receiver == null)
            {
                // P1-7：hex dump 仅在 Debug 启用时构造，避免投递热路径的无效分配。
                if (_log?.IsDebugEnabled == true)
                {
                    int dumpLen = Math.Min(data.Length, 20);
                    string hexDump = BitConverter.ToString(data, 0, dumpLen).Replace("-", " ");
                    _log.Debug($"[Adapter] RX(buffered-no-rx) CAN ID=0x{canId:X} [{data.Length}字节] [{hexDump}{(data.Length > 20 ? "..." : "")}] queued={bufferedCount} rxId=0x{_rxId:X}");
                }
                return;
            }

            // ★ 增强日志: 输出帧数据前 20 字节 hex dump，便于诊断 ECU 格式（P1-7：仅 Debug 启用时构造）
            if (_log?.IsDebugEnabled == true)
            {
                int dumpLen = Math.Min(data.Length, 20);
                string hexDump = BitConverter.ToString(data, 0, dumpLen).Replace("-", " ");
                _log.Debug($"[Adapter] RX CAN ID=0x{canId:X} [{data.Length}字节] [{hexDump}{(data.Length > 20 ? "..." : "")}]");
            }
        }
		
		/// <summary>
        /// M-24 修复：清理队列中已取消的 PendingReceiver，防止无界内存增长。
        /// 在 OnMessageReceived 时顺带清理，无需额外定时器。
        /// </summary>
        private void CleanupCancelledReceivers(ConcurrentQueue<PendingReceiver> queue)
        {
            // 仅当队列较大时才清理，避免每次都遍历
            if (queue.Count < 10) return;

            try
            {
                // 重新入队未取消的，清理已取消的
                var valid = new List<PendingReceiver>();
                while (queue.TryDequeue(out var r))
                {
                    if (r.IsCancelled)
                        r.Cts.Dispose();
                    else
                        valid.Add(r);
                }
                foreach (var r in valid)
                    queue.Enqueue(r);
            }
            catch (ObjectDisposedException) { /* 并发下 CTS 已被释放，忽略（AGENTS §5.2.1-1 释放路径）*/ }
        }

        void ICanMessageObserver.OnChannelStatusChanged(object sender, ChannelStatusInfo status)
        {
            // 修复 P1-13：通道状态变化时检测断开/错误，触发 ErrorOccurred 通知上层
            if (_channel >= 0 && status.ChannelNumber == _channel)
            {
                LogDebug($"[Adapter] Ch={status.ChannelNumber} 状态变更: Connected={status.IsConnected}");

                // 检测断开或故障状态（BUS-OFF 等），触发错误事件通知 UDS 协议栈。
                // 类别为 ChannelError：总线生命周期事件而非诊断执行结果，
                // 呈现层据此仅记文件日志、不写入诊断日志 DataGrid
                if (status.State == ChannelConnectionState.Disconnected ||
                    status.State == ChannelConnectionState.Faulted)
                {
                    var errorMsg = status.State == ChannelConnectionState.Faulted
                        ? $"CAN 通道故障 (BUS-OFF/Faulted): Ch={status.ChannelNumber}"
                        : $"CAN 通道断开: Ch={status.ChannelNumber}";
                    if (!string.IsNullOrEmpty(status.ErrorMessage))
                        errorMsg += $" — {status.ErrorMessage}";

                    _log?.Error($"[Adapter] {errorMsg}");
                    ErrorOccurred?.Invoke(errorMsg, null, UdsErrorKind.ChannelError);
                }
            }
        }

        #endregion

        #region IDisposable

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Close();
        }

        #endregion

        #region 辅助

        private void ThrowIfNotOpen()
        {
            if (!_isOpen || _disposed) throw new InvalidOperationException("CAN 适配器未打开");
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(CanControllerAdapter));
        }

        #endregion

        /// <summary>待接收请求的内部结构</summary>
        private sealed class PendingReceiver
        {
            public TaskCompletionSource<byte[]> Tcs { get; }
            public CancellationTokenSource Cts { get; }
            public volatile bool IsCancelled;

            public PendingReceiver(TaskCompletionSource<byte[]> tcs, CancellationTokenSource cts)
            {
                Tcs = tcs;
                Cts = cts;
            }
        }

        /// <summary>
        /// 接收等待句柄实现 — 注册阶段（构造）已完成「帧缓存查询 / 等待者入队」，
        /// <see cref="AsyncWait"/> 阶段才起算响应超时，使请求可以在发送前就完成注册。
        ///
        /// 线程与生命周期说明：
        ///   1. 已注册的等待者可能在本类 AsyncWait 之前就被 OnMessageReceived 投递并释放其 CTS，
        ///      故本类捕获注册时的外部取消令牌（而非引用 receiver.Cts）用于联动取消；
        ///   2. 释放未消费的句柄会把等待者标记为取消，OnMessageReceived 据此丢弃迟到帧，
        ///      不会吞掉后续响应帧。
        /// </summary>
        private sealed class PendingReceiveHandle : ICanReceiveHandle
        {
            private readonly uint _canId;
            private readonly CancellationToken _ct;
            private readonly byte[]? _readyData;
            private readonly PendingReceiver? _receiver;
            private int _disposed; // 0=未释放, 1=已释放

            /// <summary>构造句柄 — 帧缓存命中时传入就绪数据，否则传入已入队的等待者</summary>
            public PendingReceiveHandle(uint canId, byte[]? readyData, PendingReceiver? receiver, CancellationToken ct)
            {
                _canId = canId;
                _readyData = readyData;
                _receiver = receiver;
                _ct = ct;
            }

            public async Task<byte[]> AsyncWait(int timeoutMs, CancellationToken ct = default)
            {
                // 注册时帧缓存已命中：数据就绪，无需等待（也不涉及超时与取消联动）
                if (_readyData != null) return _readyData;

                var receiver = _receiver!;

                using var timeoutCts = new CancellationTokenSource(timeoutMs);
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(_ct, ct, timeoutCts.Token);

                linkedCts.Token.Register(() =>
                {
                    // 标记为超时/取消，让 OnMessageReceived 跳过此 receiver
                    receiver.IsCancelled = true;
                    // U-6 修复：超时/取消时立即 Dispose CTS，避免 PendingReceiver 泄漏。
                    // 原问题：若该 canId 再无报文到达，OnMessageReceived 不会触发清理，
                    // 队列中的 cancelled receiver 及其 CTS 将永久残留，造成内存泄漏。
                    // 此处主动释放 CTS，receiver 本身由 OnMessageReceived 后续遍历时清理，
                    // 或由 _pendingQueues 的定期清理兜底（若仍残留则仅占轻量内存）。
                    try { receiver.Cts.Dispose(); }
                    catch (ObjectDisposedException) { /* CTS 已被并发释放（§5.2.1-2） */ }
                    receiver.Tcs.TrySetException(new TimeoutException(
                        $"接收超时: CAN ID=0x{_canId:X} ({timeoutMs}ms)"));
                }, useSynchronizationContext: false);

                return await receiver.Tcs.Task;
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

                var receiver = _receiver;
                if (receiver == null) return;

                // 未消费即释放（发送失败/请求取消）：标记取消，使 OnMessageReceived 丢弃本等待者，
                // 并交由下一次 ClearPendingReceivers 清理——避免残留等待者吞掉后续响应帧
                receiver.IsCancelled = true;
                try { receiver.Cts.Dispose(); }
                catch (ObjectDisposedException) { /* CTS 已被投递路径或超时回调释放（§5.2.1-1） */ }
            }
        }
    }
}