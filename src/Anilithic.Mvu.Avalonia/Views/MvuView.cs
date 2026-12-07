using Anilithic.Mvu.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Declarative;
using Avalonia.Threading;

namespace Anilithic.Mvu.Avalonia;

/// <summary>
/// Avalonia 声明式视图基类：以显式 Lazy 初始化构建根控件，并管理该次构建对应的 <see cref="BindingScope"/>。
/// </summary>
/// <remarks>
/// <para>
/// 视图资源分为存在期资源（属性绑定、DataContext 监听）与附着期资源（依赖可视树的监听或任务）。
/// 首次构建建立临时作用域，成功后转为活动作用域；再次 Attach 创建新的附着期作用域并同步当前业务状态。
/// </para>
/// <para>
/// 永久关闭时调用 <see cref="Dispose"/> 释放作用域；创建 Store 的拥有者负责调用
/// <see cref="Store{TModel,TMsg}.Stop"/>。
/// </para>
/// </remarks>
public abstract class MvuView : ViewBase
{
    private BindingScope? _buildScope;
    private BindingScope? _attachmentScope;
    private int _disposed;

    /// <summary>创建延迟初始化的视图。</summary>
    protected MvuView()
        : base(ViewInitializationStrategy.Lazy)
    {
    }

    /// <summary>当前存在期绑定作用域；构建完成前为 <see langword="null"/>。</summary>
    public BindingScope? Bindings => _buildScope;

    /// <summary>当前附着期绑定作用域；未附着时为 <see langword="null"/>。</summary>
    public BindingScope? AttachmentBindings => _attachmentScope;

    /// <summary>是否已永久关闭。</summary>
    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    /// <summary>构建视图内容。作用域负责登记属性绑定与视图拥有的资源。</summary>
    /// <param name="bindings">本次构建的绑定作用域。</param>
    /// <returns>视图根控件。</returns>
    protected abstract Control Build(BindingScope bindings);

    /// <summary>视图附着到可视树时调用；登记的资源在 Detach 时释放。</summary>
    /// <param name="scope">本次附着的作用域。</param>
    protected virtual void Attach(BindingScope scope)
    {
    }

    /// <summary>视图从可视树分离时调用。</summary>
    protected virtual void Detach()
    {
    }

    /// <inheritdoc />
    protected sealed override object Build()
    {
        var scope = new BindingScope(ReportScopeFault);

        try
        {
            Control root = Build(scope);
            ArgumentNullException.ThrowIfNull(root, nameof(root));
            _buildScope = scope;

            // 热重载时视图仍附着在可视树上：重建后重新登记附着期资源。
            if (VisualRoot is not null)
                Dispatcher.UIThread.Post(ReattachIfNeeded, DispatcherPriority.Loaded);

            return root;
        }
        catch (Exception ex)
        {
            scope.Dispose();
            MvuAvaloniaDiagnostics.Report(FaultStage.Binding, "ViewBuildFailed", "视图构建失败。", ex);
            throw;
        }
    }

    /// <inheritdoc />
    protected override void OnBeforeReload()
    {
        DisposeScopes();
        base.OnBeforeReload();
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        if (IsDisposed)
            return;

        _attachmentScope ??= new BindingScope(ReportScopeFault);

        try
        {
            Attach(_attachmentScope);
        }
        catch (Exception ex)
        {
            MvuAvaloniaDiagnostics.Report(FaultStage.Binding, "ViewAttachFailed", "视图附着失败。", ex);
        }
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        BindingScope? scope = _attachmentScope;
        _attachmentScope = null;

        try
        {
            Detach();
        }
        catch (Exception ex)
        {
            MvuAvaloniaDiagnostics.Report(FaultStage.Binding, "ViewDetachFailed", "视图分离失败。", ex);
        }

        DisposeScope(scope);
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>永久关闭视图并释放全部作用域。可重复调用。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        DisposeScopes();
    }

    private void ReattachIfNeeded()
    {
        if (IsDisposed || VisualRoot is null)
            return;

        if (_attachmentScope is not null)
            return;

        var scope = new BindingScope(ReportScopeFault);
        _attachmentScope = scope;

        try
        {
            Attach(scope);
        }
        catch (Exception ex)
        {
            MvuAvaloniaDiagnostics.Report(FaultStage.Binding, "ViewAttachFailed", "视图附着失败。", ex);
        }
    }

    private void DisposeScopes()
    {
        BindingScope? attachment = _attachmentScope;
        _attachmentScope = null;
        BindingScope? build = _buildScope;
        _buildScope = null;

        DisposeScope(attachment);
        DisposeScope(build);
    }

    private void DisposeScope(BindingScope? scope)
    {
        if (scope is null)
            return;

        try
        {
            scope.Dispose();
        }
        catch (Exception ex)
        {
            ReportScopeFault(ex);
        }
    }

    private void ReportScopeFault(Exception error) =>
        MvuAvaloniaDiagnostics.Report(FaultStage.Binding, "ScopeReleaseFailed", "视图资源释放失败。", error);
}
