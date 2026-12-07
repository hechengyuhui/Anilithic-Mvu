using Anilithic.Mvu.Diagnostics;

namespace Anilithic.Mvu.Runtime;

/// <summary>
/// 有界异步诊断通道。重复故障由应用侧聚合；缓冲满时只保留计数，业务消息与终态通道继续独立处理。
/// </summary>
/// <remarks>
/// 故障先进入有界队列，再用单个缓存委托把整批故障投递到执行上下文，避免每条故障创建闭包并排队。
/// 应用侧回调应在执行上下文之外完成写盘等重工作；该回调本身仍按文档约定在上下文中被调用。
/// </remarks>
internal sealed class FaultReporter
{
    private readonly IExecutionContext _context;
    private readonly Action<RuntimeFault>? _sink;
    private readonly int _capacity;
    private readonly object _gate = new();
    private readonly Queue<RuntimeFault> _queue = new();
    private readonly Action _deliverAction;
    private long _sequence;
    private int _pending;
    private int _deliveryScheduled;
    private long _total;
    private long _dropped;
    private int _sinkFailed;
    private long _sinkFailures;
    private int _closed;
    private RuntimeFault? _last;

    public FaultReporter(IExecutionContext context, Action<RuntimeFault>? sink, int capacity)
    {
        _context = context;
        _sink = sink;
        _capacity = Math.Max(1, capacity);
        _deliverAction = Deliver;
    }

    public long Total => Interlocked.Read(ref _total);

    public long Dropped => Interlocked.Read(ref _dropped);

    public long SinkFailures => Interlocked.Read(ref _sinkFailures);

    public RuntimeFault? Last => Volatile.Read(ref _last);

    public void Report(FaultStage stage, string code, string message, Exception? exception = null)
    {
        if (message is null)
            return;

        var fault = new RuntimeFault(
            Interlocked.Increment(ref _sequence),
            DateTimeOffset.UtcNow,
            stage,
            code,
            message,
            exception);

        Volatile.Write(ref _last, fault);
        Interlocked.Increment(ref _total);

        if (_sink is null || Volatile.Read(ref _closed) != 0)
            return;

        lock (_gate)
        {
            if (_pending >= _capacity)
            {
                Interlocked.Increment(ref _dropped);
                return;
            }

            _queue.Enqueue(fault);
            _pending++;
        }

        if (Interlocked.Exchange(ref _deliveryScheduled, 1) != 0)
            return;

        if (_context.TryPost(_deliverAction))
            return;

        // 上下文已不可用：清空待投递故障并计入丢弃，避免永久占用缓冲。
        Interlocked.Exchange(ref _deliveryScheduled, 0);
        DropQueued();
    }

    public void Close()
    {
        Interlocked.Exchange(ref _closed, 1);
        DropQueued();
    }

    private void Deliver()
    {
        Interlocked.Exchange(ref _deliveryScheduled, 0);

        while (true)
        {
            RuntimeFault fault;
            lock (_gate)
            {
                if (_queue.Count == 0)
                    return;

                fault = _queue.Dequeue();
                _pending--;
            }

            if (Volatile.Read(ref _closed) != 0 || Volatile.Read(ref _sinkFailed) != 0)
            {
                DropQueued();
                return;
            }

            try
            {
                _sink!(fault);
            }
            catch (Exception)
            {
                // 诊断回调抛出异常时停止向它连续发送，避免异常或重试循环。
                Interlocked.Exchange(ref _sinkFailed, 1);
                Interlocked.Increment(ref _sinkFailures);
                DropQueued();
                return;
            }
        }
    }

    private void DropQueued()
    {
        lock (_gate)
        {
            if (_queue.Count == 0)
                return;

            Interlocked.Add(ref _dropped, _queue.Count);
            _queue.Clear();
            _pending = 0;
        }
    }
}
