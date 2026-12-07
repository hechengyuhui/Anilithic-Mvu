using Avalonia.Controls;

namespace Anilithic.Mvu.Avalonia.Tests;

public sealed class PropertyBindingTests
{
    [AvaloniaFact]
    public void BindMvuWritesInitialAndSubsequentValues()
    {
        using var harness = new AvaloniaHarness();
        using var scope = new BindingScope();
        var textBlock = new TextBlock();

        textBlock.BindMvu(
            TextBlock.TextProperty,
            harness.Store,
            static model => model.Count,
            static count => $"结果：{count}",
            scope);

        Assert.Equal("结果：0", textBlock.Text);

        harness.Send(new FormMsg.Increment());

        Assert.Equal("结果：1", textBlock.Text);
    }

    [AvaloniaFact]
    public void UnchangedBusinessValueSkipsConversion()
    {
        using var harness = new AvaloniaHarness();
        using var scope = new BindingScope();
        int conversions = 0;
        var textBlock = new TextBlock();

        textBlock.BindMvu(
            TextBlock.TextProperty,
            harness.Store,
            static model => model.Count,
            count =>
            {
                conversions++;
                return count.ToString();
            },
            scope);

        Assert.Equal(1, conversions);

        // 与 Count 无关的状态变化不应触发格式化。
        harness.Send(new FormMsg.ToggleLoading());

        Assert.Equal(1, conversions);
    }

    [AvaloniaFact]
    public void DirectProjectionOverloadBindsValueType()
    {
        using var harness = new AvaloniaHarness();
        using var scope = new BindingScope();
        var checkBox = new CheckBox();

        checkBox.BindMvu(CheckBox.IsCheckedProperty, harness.Store, static model => model.Loading, scope);

        Assert.False(checkBox.IsChecked);

        harness.Send(new FormMsg.ToggleLoading());

        Assert.True(checkBox.IsChecked);
    }

    [AvaloniaFact]
    public void SetterOverloadWritesThroughClrProperty()
    {
        using var harness = new AvaloniaHarness();
        using var scope = new BindingScope();
        var border = new Border();

        border.BindMvu(
            harness.Store,
            static model => model.Count,
            static (control, count) => control.Width = count,
            scope);

        Assert.Equal(0, border.Width);

        harness.Send(new FormMsg.Increment());

        Assert.Equal(1, border.Width);
    }

    [AvaloniaFact]
    public void CustomComparerSuppressesEqualWriteBack()
    {
        using var harness = new AvaloniaHarness();
        using var scope = new BindingScope();
        int conversions = 0;
        var textBlock = new TextBlock();

        textBlock.BindMvu(
            TextBlock.TextProperty,
            harness.Store,
            static model => model.Text,
            text =>
            {
                conversions++;
                return $"文本：{text}";
            },
            scope,
            comparer: StringComparer.OrdinalIgnoreCase);

        harness.Send(new FormMsg.ResetText("abc", 1));
        Assert.Equal("文本：abc", textBlock.Text);
        int afterFirst = conversions;

        // 仅大小写不同：业务值相等，不重新格式化、不写控件。
        harness.Send(new FormMsg.ResetText("ABC", 2));

        Assert.Equal(afterFirst, conversions);
        Assert.Equal("文本：abc", textBlock.Text);

        // 业务值真正变化时才写回。
        harness.Send(new FormMsg.ResetText("xyz", 3));

        Assert.Equal(afterFirst + 1, conversions);
        Assert.Equal("文本：xyz", textBlock.Text);
    }

    [AvaloniaFact]
    public void BindingFailureRecoversOnceThenReportsFailed()
    {
        using var harness = new AvaloniaHarness();
        using var scope = new BindingScope();
        using var boundary = new ErrorBoundary("page", "text", harness.Context);
        var textBlock = new TextBlock();
        bool throwOnNext = false;

        textBlock.BindMvu(
            TextBlock.TextProperty,
            harness.Store,
            model =>
            {
                if (throwOnNext)
                {
                    throwOnNext = false;
                    throw new InvalidOperationException("projection");
                }

                return model.Count;
            },
            count => count.ToString(),
            scope,
            boundary: boundary);

        Assert.Equal("0", textBlock.Text);

        // 第一次失败：自动恢复一次，重建后读取最新状态。
        throwOnNext = true;
        harness.Send(new FormMsg.Increment());
        harness.Pump();

        Assert.Equal(ErrorBoundaryState.Healthy, boundary.State);
        Assert.Equal(1, boundary.RecoveryCount);
        Assert.Equal("1", textBlock.Text);

        // 同一失败代次内再次失败：自动恢复额度已用尽，进入 Failed 并保留最后一次可用内容。
        throwOnNext = true;
        harness.Send(new FormMsg.Increment());
        harness.Pump();

        Assert.Equal(ErrorBoundaryState.Failed, boundary.State);
        Assert.Equal("1", textBlock.Text);
    }

    [AvaloniaFact]
    public void FailedRebuildKeepsLastPublishedValue()
    {
        using var harness = new AvaloniaHarness();
        using var scope = new BindingScope();
        using var boundary = new ErrorBoundary("page", "text", harness.Context);
        var textBlock = new TextBlock();
        bool throwOnce = false;
        bool alwaysThrow = false;

        textBlock.BindMvu(
            TextBlock.TextProperty,
            harness.Store,
            model =>
            {
                if (alwaysThrow)
                    throw new InvalidOperationException("persistent");

                if (throwOnce)
                {
                    throwOnce = false;
                    throw new InvalidOperationException("once");
                }

                return model.Count;
            },
            count => count.ToString(),
            scope,
            boundary: boundary);

        Assert.Equal("0", textBlock.Text);

        // 第一次失败后自动恢复成功，写入最新值。
        throwOnce = true;
        harness.Send(new FormMsg.Increment());
        harness.Pump();

        Assert.Equal(ErrorBoundaryState.Healthy, boundary.State);
        Assert.Equal("1", textBlock.Text);

        // 用户重试触发的重建仍失败：边界进入 Failed，控件保留最后一次可用值。
        alwaysThrow = true;
        Assert.True(boundary.TryRequestRecovery());
        harness.Pump();

        Assert.Equal(ErrorBoundaryState.Failed, boundary.State);
        Assert.Equal("1", textBlock.Text);
    }

    [AvaloniaFact]
    public void DisposingScopeDetachesBinding()
    {
        using var harness = new AvaloniaHarness();
        var scope = new BindingScope();
        var textBlock = new TextBlock();

        textBlock.BindMvu(
            TextBlock.TextProperty,
            harness.Store,
            static model => model.Count,
            static count => count.ToString(),
            scope);

        Assert.Equal("0", textBlock.Text);

        // 释放绑定会撤销属性连接，控件回到未设置状态；后续状态变化不再写入。
        scope.Dispose();
        Assert.Null(textBlock.Text);

        harness.Send(new FormMsg.Increment());

        Assert.Null(textBlock.Text);
        Assert.True(scope.IsDisposed);
    }
}
