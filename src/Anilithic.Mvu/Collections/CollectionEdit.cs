namespace Anilithic.Mvu;

/// <summary>
/// 单条集合差异操作。索引相对于执行该操作之前的集合状态。
/// </summary>
/// <typeparam name="T">条目类型。</typeparam>
/// <param name="Kind">操作种类。</param>
/// <param name="Index">目标索引。</param>
/// <param name="OldIndex">Move 的源索引；其余操作忽略。</param>
/// <param name="Item">Insert 或 Replace 的新条目。</param>
public readonly record struct CollectionEdit<T>(
    CollectionEditKind Kind,
    int Index,
    int OldIndex = -1,
    T? Item = null)
    where T : class;
