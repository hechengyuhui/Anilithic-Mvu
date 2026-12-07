using Avalonia;

namespace Anilithic.Mvu.Avalonia;

/// <summary>
/// 文本编辑绑定：把原生编辑通知转换为带版本的编辑消息，并在状态回流时对齐控件文本。
/// </summary>
/// <typeparam name="TControl">控件类型。</typeparam>
/// <typeparam name="TModel">不可变业务状态类型。</typeparam>
/// <typeparam name="TMsg">封闭消息类型。</typeparam>
public sealed class MvuEditBinding<TControl, TModel, TMsg> : IDisposable
    where TControl : AvaloniaObject
    where TModel : class
{
    private readonly EditChannel<TModel, TMsg> _channel;
    private readonly IDisposable _textSubscription;
    private int _disposed;

    private MvuEditBinding(
        TControl control,
        AvaloniaProperty<string?> property,
        Store<TModel, TMsg> store,
        EditChannelOptions<TModel, TMsg> options)
    {
        var channelOptions = options with
        {
            ReadControlText = () => control.GetValue<string?>(property),
            WriteControl = text => control.SetCurrentValue(property, text)
        };

        _channel = new EditChannel<TModel, TMsg>(store, channelOptions);
        _textSubscription = control.GetObservable(property).Subscribe(new TextObserver(this));
    }

    /// <summary>创建并连接编辑绑定。</summary>
    /// <param name="control">目标控件。</param>
    /// <param name="property">可编辑的文本属性。</param>
    /// <param name="store">状态来源。</param>
    /// <param name="options">控件无关的编辑通道配置。</param>
    /// <returns>可释放的绑定句柄。</returns>
    public static MvuEditBinding<TControl, TModel, TMsg> Attach(
        TControl control,
        AvaloniaProperty<string?> property,
        Store<TModel, TMsg> store,
        EditChannelOptions<TModel, TMsg> options)
    {
        ArgumentNullException.ThrowIfNull(control);
        ArgumentNullException.ThrowIfNull(property);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(options);

        return new MvuEditBinding<TControl, TModel, TMsg>(control, property, store, options);
    }

    /// <summary>底层编辑通道，用于查询版本与接纳状态。</summary>
    public EditChannel<TModel, TMsg> Channel => _channel;

    /// <summary>提交尚未接纳的编辑消息。</summary>
    /// <returns>没有待提交值或已接纳返回 <see langword="true"/>。</returns>
    public bool Flush() => _channel.Flush();

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _textSubscription.Dispose();
        _channel.Dispose();
    }

    private sealed class TextObserver(MvuEditBinding<TControl, TModel, TMsg> owner) : IObserver<string?>
    {
        public void OnNext(string? value)
        {
            // 不允许异常进入原生属性通知管道：绑定错误改为进入诊断通道。
            try
            {
                owner._channel.Submit(value);
            }
            catch (Exception ex)
            {
                MvuAvaloniaDiagnostics.Report(
                    Diagnostics.FaultStage.Binding,
                    "EditSubmitFailed",
                    "编辑消息提交失败。",
                    ex);
            }
        }

        public void OnError(Exception error)
        {
            // 原生属性流不会以错误结束；异常由 Avalonia 属性系统处理。
        }

        public void OnCompleted()
        {
            // 控件生命周期结束时不需要额外动作。
        }
    }
}
