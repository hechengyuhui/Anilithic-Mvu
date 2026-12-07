namespace Anilithic.Mvu;

/// <summary>副作用并发模式。</summary>
public enum EffectMode
{
    /// <summary>在 Store 与应用共同的活动任务额度内启动。</summary>
    Parallel,

    /// <summary>相同 key 的旧读取请求被取消，只保留最新版本。</summary>
    Latest,

    /// <summary>相同 key 的写操作按接纳顺序启动，每次写入使用自己的操作 ID。</summary>
    Serial
}
