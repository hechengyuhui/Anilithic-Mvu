using Avalonia;

namespace Anilithic.Mvu.Avalonia;

/// <summary>
/// 文本编辑绑定的扩展方法入口。
/// </summary>
public static class MvuEditBindingExtensions
{
    /// <summary>
    /// 把可编辑文本属性连接到状态：用户输入形成带版本的编辑消息，状态回流时对齐控件文本。
    /// </summary>
    /// <typeparam name="TControl">控件类型。</typeparam>
    /// <typeparam name="TModel">不可变业务状态类型。</typeparam>
    /// <typeparam name="TMsg">封闭消息类型。</typeparam>
    /// <param name="control">目标控件。</param>
    /// <param name="property">可编辑的文本属性。</param>
    /// <param name="store">状态来源。</param>
    /// <param name="readModelText">读取模型文本。</param>
    /// <param name="readModelRevision">读取模型中的字段版本。</param>
    /// <param name="createEditMessage">把文本与版本转换为编辑消息。</param>
    /// <param name="scope">绑定作用域。</param>
    /// <param name="coalesceKey">非 <see langword="null"/> 时启用队列满时的本地最新值合并。</param>
    /// <param name="onAdmissionChanged">接纳状态变化回调；可为 <see langword="null"/>。</param>
    /// <param name="revisions">字段版本分配器；同一字段的多个编辑器应共享同一实例。</param>
    /// <returns>原控件。</returns>
    public static TControl BindEditMvu<TControl, TModel, TMsg>(
        this TControl control,
        AvaloniaProperty<string?> property,
        Store<TModel, TMsg> store,
        Func<TModel, string> readModelText,
        Func<TModel, long> readModelRevision,
        Func<string, long, TMsg> createEditMessage,
        BindingScope scope,
        string? coalesceKey = null,
        Action<DispatchResult>? onAdmissionChanged = null,
        EditRevisionSource? revisions = null)
        where TControl : AvaloniaObject
        where TModel : class
    {
        ArgumentNullException.ThrowIfNull(scope);

        var options = new EditChannelOptions<TModel, TMsg>
        {
            ReadModelText = readModelText,
            ReadModelRevision = readModelRevision,
            CreateEditMessage = createEditMessage,
            // 由 MvuEditBinding.Attach 用具体控件覆盖以下两项。
            ReadControlText = static () => null,
            WriteControl = static _ => { },
            CoalesceKey = coalesceKey,
            OnAdmissionChanged = onAdmissionChanged,
            Revisions = revisions
        };

        scope.Add(MvuEditBinding<TControl, TModel, TMsg>.Attach(control, property, store, options));
        return control;
    }
}
