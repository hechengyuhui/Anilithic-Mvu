namespace Anilithic.Mvu;

/// <summary>
/// 编辑字段的版本分配器。多个编辑器同步同一字段时应共享同一实例，
/// 使程序重置与用户输入使用同一条版本序列。
/// </summary>
public sealed class EditRevisionSource
{
    private long _revision;

    /// <summary>当前版本。</summary>
    public long Revision => Interlocked.Read(ref _revision);

    /// <summary>分配下一个版本。</summary>
    /// <returns>新版本号。</returns>
    public long Advance() => Interlocked.Increment(ref _revision);

    /// <summary>观察模型的版本，使后续分配的值严格更大。</summary>
    /// <param name="revision">模型中的版本。</param>
    public void Observe(long revision)
    {
        while (true)
        {
            long current = Interlocked.Read(ref _revision);
            if (revision <= current)
                return;

            if (Interlocked.CompareExchange(ref _revision, revision, current) == current)
                return;
        }
    }
}
