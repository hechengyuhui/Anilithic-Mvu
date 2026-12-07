namespace Anilithic.Mvu;

/// <summary>
/// 列表差异计算的复用工作区：避免每次同步重新分配工作列表、操作列表与键集合。
/// </summary>
/// <remarks>
/// 工作区不是线程安全的，也不支持并发调用；返回的操作列表在下一次 <c>Plan</c> 调用时被覆盖。
/// 列表绑定在单条同步链中使用它，因此可以安全复用。
/// </remarks>
/// <typeparam name="TItem">条目类型。</typeparam>
/// <typeparam name="TKey">业务键类型。</typeparam>
public sealed class KeyedPlanBuffer<TItem, TKey>
    where TItem : class
    where TKey : notnull
{
    internal readonly List<TItem> Work = new();
    internal readonly List<CollectionEdit<TItem>> Edits = new();
    internal readonly List<CollectionEdit<TItem>> Replacements = new();
    internal HashSet<TKey> Keys;

    /// <summary>当前操作列表的保留容量，用于诊断内存占用。</summary>
    public int RetainedEditCapacity => Edits.Capacity;

    /// <summary>创建复用工作区。</summary>
    /// <param name="keyComparer">业务键比较器；为 <see langword="null"/> 时使用默认比较器。</param>
    /// <param name="itemComparer">条目比较器；为 <see langword="null"/> 时使用默认比较器。</param>
    public KeyedPlanBuffer(
        IEqualityComparer<TKey>? keyComparer = null,
        IEqualityComparer<TItem>? itemComparer = null)
    {
        KeyComparer = keyComparer ?? EqualityComparer<TKey>.Default;
        ItemComparer = itemComparer ?? EqualityComparer<TItem>.Default;
        Keys = new HashSet<TKey>(KeyComparer);
    }

    /// <summary>业务键比较器。</summary>
    public IEqualityComparer<TKey> KeyComparer { get; }

    /// <summary>条目比较器。</summary>
    public IEqualityComparer<TItem> ItemComparer { get; }

    internal void Begin(int expectedCount, bool structural)
    {
        // 列表显著缩小或清空时释放过大的工作区，避免常驻峰值内存。
        if (expectedCount == 0 || (expectedCount < 256 && Work.Capacity > 4_096))
            Trim();

        Work.Clear();
        Edits.Clear();
        Replacements.Clear();

        if (!structural)
            return;

        Keys.Clear();
        Keys.EnsureCapacity(expectedCount);

        if (Work.Capacity < expectedCount)
            Work.Capacity = expectedCount;
    }

    /// <summary>把工作区容量收缩到当前内容大小；空闲或列表缩小时调用。</summary>
    public void Trim()
    {
        Work.TrimExcess();
        Edits.TrimExcess();
        Replacements.TrimExcess();
        Keys.TrimExcess();
    }
}
