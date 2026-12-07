namespace Anilithic.Mvu.Runtime;

/// <summary>队列中的一条工作项。</summary>
/// <param name="Message">消息载荷。</param>
/// <param name="IsTerminal">是否为已接纳操作的终态消息（占用预留位置，不受普通容量限制）。</param>
/// <param name="CoalesceKey">允许合并的绝对值 key；普通命令为 <see langword="null"/>。</param>
internal readonly record struct WorkItem<TMsg>(
    TMsg Message,
    bool IsTerminal,
    string? CoalesceKey);

/// <summary>
/// 有界消息队列。支持 O(1) 尾部合并与批量出队，出队后按阈值压缩底层列表。
/// </summary>
internal sealed class MessageQueue<TMsg>
{
    private const int CompactionThreshold = 1024;

    private readonly List<WorkItem<TMsg>> _items = new(64);
    private int _head;

    public int Count => _items.Count - _head;

    /// <summary>底层列表当前容量，用于观测突发流量后的内存保留。</summary>
    public int Capacity => _items.Capacity;

    public void Enqueue(in WorkItem<TMsg> item) => _items.Add(item);

    public bool TryDequeue(out WorkItem<TMsg> item)
    {
        if (_head >= _items.Count)
        {
            item = default;
            return false;
        }

        item = _items[_head++];
        if (_head == _items.Count)
        {
            _items.Clear();
            _head = 0;
            TrimExcess();
        }
        else if (_head >= CompactionThreshold)
        {
            _items.RemoveRange(0, _head);
            _head = 0;
        }

        return true;
    }

    /// <summary>队尾是同 key 的可合并消息时替换其载荷。普通命令与终态消息构成顺序边界。</summary>
    public bool TryCoalesceTail(string key, TMsg message)
    {
        if (_head >= _items.Count)
            return false;

        int index = _items.Count - 1;
        WorkItem<TMsg> tail = _items[index];
        if (tail.IsTerminal || !string.Equals(tail.CoalesceKey, key, StringComparison.Ordinal))
            return false;

        _items[index] = tail with { Message = message };
        return true;
    }

    public void Clear()
    {
        _items.Clear();
        _head = 0;
        TrimExcess();
    }

    // 突发流量后释放过大的底层数组，避免空队列长期保留数 MB 容量。
    private void TrimExcess()
    {
        if (_items.Capacity > 256)
            _items.Capacity = 64;
    }
}
