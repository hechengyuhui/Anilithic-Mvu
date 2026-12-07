using System.Collections.Immutable;
using System.Collections.ObjectModel;

namespace Anilithic.Mvu;

/// <summary>
/// 按业务键计算集合差异并分批应用到原生通知集合。与 UI 框架无关，可由各适配层复用。
/// </summary>
/// <remarks>
/// <see cref="Plan{T,TKey}(IReadOnlyList{T}, ImmutableArray{T}, Func{T,TKey}, IEqualityComparer{TKey}?, IEqualityComparer{T}, CancellationToken)"/>
/// 是原子纯计算：输入为两个不可变快照，键与条目比较器必须是确定性的纯函数。
/// 需要频繁同步的场景可复用 <see cref="KeyedPlanBuffer{TItem,TKey}"/>，避免重复分配工作列表。
/// <see cref="ApplyBatch{T}"/> 逐条产生原生集合通知，并按时间预算切片。
/// </remarks>
public static class KeyedItems
{
    /// <summary>计算从 <paramref name="current"/> 到 <paramref name="next"/> 的操作序列。</summary>
    /// <typeparam name="T">条目类型。</typeparam>
    /// <typeparam name="TKey">业务键类型。</typeparam>
    /// <param name="current">当前已显示的条目顺序。</param>
    /// <param name="next">目标快照。</param>
    /// <param name="key">业务键选择器。</param>
    /// <param name="keyComparer">业务键比较器；为 <see langword="null"/> 时使用默认比较器。</param>
    /// <param name="itemComparer">条目比较器；为 <see langword="null"/> 时使用默认比较器。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>操作序列；没有任何变化时为空数组。</returns>
    /// <exception cref="ArgumentException">目标快照中存在重复业务键。</exception>
    public static IReadOnlyList<CollectionEdit<T>> Plan<T, TKey>(
        IReadOnlyList<T> current,
        ImmutableArray<T> next,
        Func<T, TKey> key,
        IEqualityComparer<TKey>? keyComparer = null,
        IEqualityComparer<T>? itemComparer = null,
        CancellationToken cancellationToken = default)
        where T : class
        where TKey : notnull
    {
        var buffer = new KeyedPlanBuffer<T, TKey>(keyComparer, itemComparer);
        return Plan(current, next, key, buffer, cancellationToken);
    }

    /// <summary>使用复用工作区计算操作序列。返回的列表在下一次 Plan 调用时被覆盖。</summary>
    /// <typeparam name="T">条目类型。</typeparam>
    /// <typeparam name="TKey">业务键类型。</typeparam>
    /// <param name="current">当前已显示的条目顺序。</param>
    /// <param name="next">目标快照。</param>
    /// <param name="key">业务键选择器。</param>
    /// <param name="buffer">复用的工作区；调用方负责保证不并发使用。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>操作序列；没有任何变化时为空数组。</returns>
    /// <exception cref="ArgumentException">目标快照中存在重复业务键。</exception>
    public static IReadOnlyList<CollectionEdit<T>> Plan<T, TKey>(
        IReadOnlyList<T> current,
        ImmutableArray<T> next,
        Func<T, TKey> key,
        KeyedPlanBuffer<T, TKey> buffer,
        CancellationToken cancellationToken = default)
        where T : class
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(buffer);

        IEqualityComparer<TKey> keyComparer = buffer.KeyComparer;
        IEqualityComparer<T> itemComparer = buffer.ItemComparer;
        next = next.IsDefault ? [] : next;
        cancellationToken.ThrowIfCancellationRequested();

        // 当前投影的键已保证唯一；键顺序相同可走线性快路径。
        bool sameKeys = current.Count == next.Length;
        for (int i = 0; sameKeys && i < current.Count; i++)
        {
            if ((i & 127) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            sameKeys = keyComparer.Equals(key(current[i]), key(next[i]));
        }

        if (sameKeys)
        {
            buffer.Begin(next.Length, structural: false);
            for (int i = 0; i < next.Length; i++)
            {
                if ((i & 127) == 0)
                    cancellationToken.ThrowIfCancellationRequested();

                if (!itemComparer.Equals(current[i], next[i]))
                    buffer.Replacements.Add(new CollectionEdit<T>(CollectionEditKind.Replace, i, Item: next[i]));
            }

            TrimSparse(buffer.Replacements);
            return buffer.Replacements.Count == 0 ? [] : buffer.Replacements;
        }

        buffer.Begin(next.Length, structural: true);
        HashSet<TKey> nextKeys = buffer.Keys;
        int checkedItems = 0;
        foreach (T item in next)
        {
            if ((checkedItems++ & 127) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            if (!nextKeys.Add(key(item)))
                throw new ArgumentException("条目业务键重复。", nameof(next));
        }

        // 常见重排（拖拽一项、列表轮换）只移动一个元素；通用算法会退化成 O(n) 个 Move，
        // 既慢又让原生集合产生大量通知。这里先做 O(n) 的单次移动识别。
        if (TryPlanSingleMove(current, next, key, buffer, cancellationToken))
            return buffer.Edits;

        List<T> work = buffer.Work;
        List<CollectionEdit<T>> edits = buffer.Edits;
        work.AddRange(current);

        for (int i = work.Count - 1; i >= 0; i--)
        {
            if ((i & 127) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            if (!nextKeys.Contains(key(work[i])))
            {
                work.RemoveAt(i);
                edits.Add(new CollectionEdit<T>(CollectionEditKind.Remove, i));
            }
        }

        for (int i = 0; i < next.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            T desired = next[i];
            TKey desiredKey = key(desired);
            int found = i;

            while (found < work.Count && !keyComparer.Equals(key(work[found]), desiredKey))
            {
                if ((found & 127) == 0)
                    cancellationToken.ThrowIfCancellationRequested();

                found++;
            }

            if (found == work.Count)
            {
                work.Insert(i, desired);
                edits.Add(new CollectionEdit<T>(CollectionEditKind.Insert, i, Item: desired));
                continue;
            }

            if (found != i)
            {
                T moved = work[found];
                work.RemoveAt(found);
                work.Insert(i, moved);
                edits.Add(new CollectionEdit<T>(CollectionEditKind.Move, i, found));
            }

            if (!itemComparer.Equals(work[i], desired))
            {
                work[i] = desired;
                edits.Add(new CollectionEdit<T>(CollectionEditKind.Replace, i, Item: desired));
            }
        }

        TrimSparse(edits);
        return edits;
    }

    // 大计划的 List 容量按 1.5x 增长，可能比实际操作数多出 60%；收缩到精确数量后，
    // 同样规模的后续同步仍可复用，不牺牲常驻路径。
    private static void TrimSparse<T>(List<CollectionEdit<T>> edits)
        where T : class
    {
        if (edits.Count >= 4_096 && edits.Capacity > edits.Count + (edits.Count / 2))
            edits.TrimExcess();
    }

    /// <summary>
    /// 识别“只移动一个元素”的重排：next[first..last] 由 current 的同一区间左移或右移一位得到。
    /// 返回一个 Move 操作，再按移动后的位置补齐内容替换。
    /// </summary>
    private static bool TryPlanSingleMove<T, TKey>(
        IReadOnlyList<T> current,
        ImmutableArray<T> next,
        Func<T, TKey> key,
        KeyedPlanBuffer<T, TKey> buffer,
        CancellationToken cancellationToken)
        where T : class
        where TKey : notnull
    {
        int length = next.Length;
        if (length < 2 || current.Count != length)
            return false;

        int first = -1;
        int last = -1;
        for (int i = 0; i < length; i++)
        {
            if ((i & 127) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            if (!buffer.KeyComparer.Equals(key(current[i]), key(next[i])))
            {
                if (first < 0)
                    first = i;

                last = i;
            }
        }

        // 没有键差异应由同键快路径处理；这里只处理真正的重排。
        if (first < 0)
            return false;

        // 左移：current[first] 移到 last，区间内每个元素前移一位。
        bool movedLeft = buffer.KeyComparer.Equals(key(next[last]), key(current[first]));
        for (int i = first; movedLeft && i < last; i++)
        {
            if ((i & 127) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            movedLeft = buffer.KeyComparer.Equals(key(next[i]), key(current[i + 1]));
        }

        // 右移：current[last] 移到 first，区间内每个元素后移一位。
        bool movedRight = !movedLeft && buffer.KeyComparer.Equals(key(next[first]), key(current[last]));
        for (int i = first + 1; movedRight && i <= last; i++)
        {
            if ((i & 127) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            movedRight = buffer.KeyComparer.Equals(key(next[i]), key(current[i - 1]));
        }

        if (!movedLeft && !movedRight)
            return false;

        List<CollectionEdit<T>> edits = buffer.Edits;
        if (movedLeft)
            edits.Add(new CollectionEdit<T>(CollectionEditKind.Move, last, OldIndex: first));
        else
            edits.Add(new CollectionEdit<T>(CollectionEditKind.Move, first, OldIndex: last));

        // 移动后键顺序已一致；再按对齐关系补充内容变化。
        for (int i = 0; i < length; i++)
        {
            if ((i & 127) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            int source;
            if (movedLeft)
            {
                source = i < first ? i
                    : i < last ? i + 1
                    : i == last ? first
                    : i;
            }
            else
            {
                source = i < first ? i
                    : i == first ? last
                    : i <= last ? i - 1
                    : i;
            }

            if (!buffer.ItemComparer.Equals(current[source], next[i]))
                edits.Add(new CollectionEdit<T>(CollectionEditKind.Replace, i, Item: next[i]));
        }

        return true;
    }

    /// <summary>
    /// 在时间预算内应用一批操作，返回下一次继续的位置。
    /// </summary>
    /// <typeparam name="T">条目类型。</typeparam>
    /// <param name="target">目标通知集合。</param>
    /// <param name="edits">操作序列。</param>
    /// <param name="start">本次开始的操作索引。</param>
    /// <param name="maxOperations">本次最多应用的操作数量。</param>
    /// <param name="timeBudget">本次时间预算。</param>
    /// <returns>下一次继续的操作索引；等于 <paramref name="edits"/> 长度时表示完成。</returns>
    public static int ApplyBatch<T>(
        ObservableCollection<T> target,
        IReadOnlyList<CollectionEdit<T>> edits,
        int start,
        int maxOperations,
        TimeSpan timeBudget)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(edits);
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        if (start > edits.Count)
            throw new ArgumentOutOfRangeException(nameof(start));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxOperations);

        if (timeBudget <= TimeSpan.Zero)
            return start;

        int end = Math.Min(edits.Count, start + maxOperations);
        int cursor = start;
        long started = System.Diagnostics.Stopwatch.GetTimestamp();

        while (cursor < end)
        {
            CollectionEdit<T> edit = edits[cursor];
            switch (edit.Kind)
            {
                case CollectionEditKind.Remove:
                    target.RemoveAt(edit.Index);
                    break;
                case CollectionEditKind.Insert:
                    target.Insert(edit.Index, edit.Item!);
                    break;
                case CollectionEditKind.Move:
                    target.Move(edit.OldIndex, edit.Index);
                    break;
                case CollectionEditKind.Replace:
                    target[edit.Index] = edit.Item!;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(edits), "未知的集合操作种类。");
            }

            cursor++;
            if (System.Diagnostics.Stopwatch.GetElapsedTime(started) >= timeBudget)
                break;
        }

        return cursor;
    }

    /// <summary>一次性应用全部操作。</summary>
    /// <typeparam name="T">条目类型。</typeparam>
    /// <param name="target">目标通知集合。</param>
    /// <param name="edits">操作序列。</param>
    public static void Apply<T>(ObservableCollection<T> target, IReadOnlyList<CollectionEdit<T>> edits)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(edits);

        int cursor = 0;
        while (cursor < edits.Count)
            cursor = ApplyBatch(target, edits, cursor, edits.Count, TimeSpan.FromHours(1));
    }
}
