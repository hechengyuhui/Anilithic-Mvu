namespace Anilithic.Mvu;

/// <summary>集合差异操作种类。</summary>
public enum CollectionEditKind
{
    /// <summary>删除指定索引。</summary>
    Remove,

    /// <summary>在指定索引插入条目。</summary>
    Insert,

    /// <summary>把 <see cref="CollectionEdit{T}.OldIndex"/> 的条目移动到 <see cref="CollectionEdit{T}.Index"/>。</summary>
    Move,

    /// <summary>用新条目替换指定索引的内容。</summary>
    Replace
}
