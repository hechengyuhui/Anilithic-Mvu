using Anilithic.Mvu.Diagnostics;

namespace Anilithic.Mvu.Avalonia;

/// <summary>
/// 属性投影的公共核心：比较业务值、必要时发布控件值、隔离失败并支持一次自动重建。
/// </summary>
internal sealed class MvuProjection<TModel, TMsg, TValue> : IDisposable
    where TModel : class
{
    private readonly Store<TModel, TMsg> _store;
    private readonly Func<TModel, TValue> _select;
    private readonly IEqualityComparer<TValue> _comparer;
    private readonly Action<TValue> _publish;
    private readonly Func<IDisposable>? _connect;
    private readonly Action? _disconnect;
    private readonly ErrorBoundary? _boundary;
    private IDisposable? _connection;
    private IDisposable? _subscription;
    private TValue? _lastValue;
    private bool _hasValue;
    private int _faulted;
    private int _disposed;
    private Exception? _lastError;

    public MvuProjection(
        Store<TModel, TMsg> store,
        Func<TModel, TValue> select,
        IEqualityComparer<TValue>? comparer,
        Action<TValue> publish,
        ErrorBoundary? boundary,
        Func<IDisposable>? connect = null,
        Action? disconnect = null)
    {
        _store = store;
        _select = select;
        _comparer = comparer ?? EqualityComparer<TValue>.Default;
        _publish = publish;
        _boundary = boundary;
        _connect = connect;
        _disconnect = disconnect;

        Connect();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        DisposeConnection();
    }

    private void Connect()
    {
        _connection = _connect?.Invoke();
        _subscription = _store.Subscribe(OnModel);
    }

    private void DisposeConnection()
    {
        _subscription?.Dispose();
        _subscription = null;
        _connection?.Dispose();
        _connection = null;
    }

    private void OnModel(TModel model)
    {
        if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _faulted) != 0)
            return;

        TValue value;
        try
        {
            value = _select(model);
            if (_hasValue && _comparer.Equals(_lastValue!, value))
                return;

            _publish(value);
        }
        catch (Exception ex)
        {
            Fail(ex);
            return;
        }

        _lastValue = value;
        _hasValue = true;
    }

    private void Fail(Exception error)
    {
        if (Interlocked.Exchange(ref _faulted, 1) != 0)
            return;

        Volatile.Write(ref _lastError, error);

        if (_boundary is not null)
        {
            _boundary.Report(error, _ => Rebuild());
            return;
        }

        MvuAvaloniaDiagnostics.Report(FaultStage.Binding, "ProjectionFailed", "属性投影失败。", error);
    }

    private void Rebuild()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        TValue? lastValue = _lastValue;
        bool hadValue = _hasValue;

        DisposeConnection();
        _lastValue = default;
        _hasValue = false;
        Interlocked.Exchange(ref _faulted, 0);
        Connect();

        // 重建后立即失败时把异常交给边界，使该代次真正进入 Failed，
        // 同时把最后一次可用值写回控件，避免失败区域留下空白。
        if (Volatile.Read(ref _faulted) != 0)
        {
            if (hadValue)
            {
                try
                {
                    _publish(lastValue!);
                    _lastValue = lastValue;
                    _hasValue = true;
                }
                catch (Exception restoreError)
                {
                    MvuAvaloniaDiagnostics.Report(
                        FaultStage.Binding,
                        "ValueRestoreFailed",
                        "绑定恢复失败后无法写回最后一次可用值。",
                        restoreError);
                }
            }

            throw new InvalidOperationException("绑定重建后仍然失败。", Volatile.Read(ref _lastError));
        }
    }
}
