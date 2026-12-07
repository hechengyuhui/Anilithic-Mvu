namespace Anilithic.Mvu;

/// <summary>
/// 单个文本编辑通道：把用户输入转换为带版本的编辑消息，并在状态回流时对齐控件文本。
/// </summary>
/// <remarks>
/// <para>
/// 回执规则：控件记录最新已发送版本，早于该版本的状态回流保持当前编辑显示；最新版本提交后再对齐 Model。
/// 程序写回期间设置重入标记，避免把写回误判为用户输入。文本相同时不写控件，保持光标、选区与输入法组合状态。
/// </para>
/// <para>
/// 所有调用应在 Store 的执行上下文中进行（UI 线程）。
/// </para>
/// </remarks>
/// <typeparam name="TModel">不可变业务状态类型。</typeparam>
/// <typeparam name="TMsg">封闭消息类型。</typeparam>
public sealed class EditChannel<TModel, TMsg> : IDisposable
    where TModel : class
{
    private readonly Store<TModel, TMsg> _store;
    private readonly EditChannelOptions<TModel, TMsg> _options;
    private readonly EditRevisionSource _revisions;
    private readonly BufferedLatest<TModel, TMsg>? _pending;
    private readonly IDisposable _subscription;
    private long _submittedRevision;
    private string _submittedText;
    private bool _applying;
    private int _disposed;

    /// <summary>创建编辑通道并立即与当前状态对齐。</summary>
    /// <param name="store">目标 Store。</param>
    /// <param name="options">控件读写与消息构造配置。</param>
    public EditChannel(Store<TModel, TMsg> store, EditChannelOptions<TModel, TMsg> options)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(options);

        _store = store;
        _options = options;
        _revisions = options.Revisions ?? new EditRevisionSource();

        TModel model = store.Model;
        _submittedRevision = options.ReadModelRevision(model);
        _revisions.Observe(_submittedRevision);
        _submittedText = options.ReadModelText(model);

        if (options.CoalesceKey is { } key)
            _pending = new BufferedLatest<TModel, TMsg>(store, key, options.OnAdmissionChanged);

        _subscription = store.Subscribe(OnModel);
    }

    /// <summary>是否存在尚未接纳的编辑消息。</summary>
    public bool HasPendingEdit => _pending?.HasPending ?? false;

    /// <summary>最近一次接纳结果；未使用合并缓冲时为 <see langword="null"/>。</summary>
    public DispatchResult? LastAdmission => _pending?.LastResult;

    /// <summary>最新已发送的字段版本。</summary>
    public long SubmittedRevision => Interlocked.Read(ref _submittedRevision);

    /// <summary>控件文本变化时调用。</summary>
    /// <param name="text">控件当前文本。</param>
    public void Submit(string? text)
    {
        if (Volatile.Read(ref _disposed) != 0 || _applying)
            return;

        string value = text ?? "";
        if (string.Equals(value, _submittedText, StringComparison.Ordinal))
            return;

        long revision = _revisions.Advance();
        _submittedRevision = revision;
        _submittedText = value;

        TMsg message = _options.CreateEditMessage(value, revision);
        if (_pending is not null)
        {
            _pending.Set(message);
            return;
        }

        // 注意：不能写成 OnAdmissionChanged?.Invoke(TryDispatch(...))，
        // 空回调会短路整个调用，使编辑消息根本不会派发。
        DispatchResult result = _store.TryDispatch(message);
        _options.OnAdmissionChanged?.Invoke(result);
    }

    /// <summary>提交尚未接纳的编辑消息。保存等命令前调用，保持队列顺序。</summary>
    /// <returns>没有待提交值或已接纳返回 <see langword="true"/>。</returns>
    public bool Flush() => _pending?.Flush() ?? true;

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _subscription.Dispose();
        _pending?.Dispose();
    }

    private void OnModel(TModel model)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        long revision = _options.ReadModelRevision(model);
        _revisions.Observe(revision);

        // 早于最新已发送版本的回执保持当前编辑显示。
        if (revision < _submittedRevision)
            return;

        _submittedRevision = revision;
        string text = _options.ReadModelText(model);
        _submittedText = text;

        string current = _options.ReadControlText() ?? "";
        if (string.Equals(current, text, StringComparison.Ordinal))
            return;

        _applying = true;
        try
        {
            _options.WriteControl(text);
        }
        finally
        {
            _applying = false;
        }
    }
}
