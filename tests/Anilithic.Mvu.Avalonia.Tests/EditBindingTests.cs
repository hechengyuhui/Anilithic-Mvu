using Avalonia;
using Avalonia.Controls;

namespace Anilithic.Mvu.Avalonia.Tests;

public sealed class EditBindingTests
{
    private static EditChannelOptions<FormModel, FormMsg> Options(string? coalesceKey = null) => new()
    {
        ReadModelText = static model => model.Text,
        ReadModelRevision = static model => model.Revision,
        CreateEditMessage = static (text, revision) => new FormMsg.Edit(text, revision),
        ReadControlText = static () => null,
        WriteControl = static _ => { },
        CoalesceKey = coalesceKey
    };

    [AvaloniaFact]
    public void BindEditMvuWritesModelTextInitially()
    {
        using var harness = new AvaloniaHarness(initial: FormModel.Empty with { Text = "hello", Revision = 0 });
        using var scope = new BindingScope();
        var textBox = new TextBox();

        textBox.BindEditMvu(
            TextBox.TextProperty,
            harness.Store,
            static model => model.Text,
            static model => model.Revision,
            static (text, revision) => new FormMsg.Edit(text, revision),
            scope);

        Assert.Equal("hello", textBox.Text);
    }

    [AvaloniaFact]
    public void UserEditDispatchesOnceAndIsNotEchoedBack()
    {
        using var harness = new AvaloniaHarness();
        using var scope = new BindingScope();
        var editor = new TextBox();

        editor.BindEditMvu(
            TextBox.TextProperty,
            harness.Store,
            static model => model.Text,
            static model => model.Revision,
            static (text, revision) => new FormMsg.Edit(text, revision),
            scope);

        editor.Text = "abc";
        harness.Pump();

        Assert.Equal("abc", harness.Store.Model.Text);
        Assert.Equal("abc", editor.Text);
        Assert.Equal(1, harness.Store.Metrics.TotalDispatched);
    }

    [AvaloniaFact]
    public void ProgrammaticWriteDoesNotProduceEditMessage()
    {
        using var harness = new AvaloniaHarness();
        using var scope = new BindingScope();
        var editor = new TextBox();

        var binding = scope.Add(MvuEditBinding<TextBox, FormModel, FormMsg>.Attach(
            editor,
            TextBox.TextProperty,
            harness.Store,
            Options()));

        harness.Send(new FormMsg.ResetText("reset", 5));

        Assert.Equal("reset", editor.Text);
        Assert.Equal(1, harness.Store.Metrics.TotalDispatched);
        Assert.False(binding.Channel.HasPendingEdit);
    }

    [AvaloniaFact]
    public void OlderModelRevisionKeepsCurrentEditingText()
    {
        using var harness = new AvaloniaHarness();
        using var scope = new BindingScope();
        var editor = new TextBox();

        editor.BindEditMvu(
            TextBox.TextProperty,
            harness.Store,
            static model => model.Text,
            static model => model.Revision,
            static (text, revision) => new FormMsg.Edit(text, revision),
            scope);

        editor.Text = "a";
        harness.Pump();
        editor.Text = "ab";
        harness.Pump();

        Assert.Equal(2, harness.Store.Model.Revision);
        Assert.Equal("ab", editor.Text);

        // 旧版本回执（强制写回）不应覆盖当前编辑。
        harness.Send(new FormMsg.Replay("stale", 1));

        Assert.Equal("stale", harness.Store.Model.Text);
        Assert.Equal("ab", editor.Text);
    }

    [AvaloniaFact]
    public void OverloadedEditKeepsLatestDraftAndFlushesLater()
    {
        using var harness = new AvaloniaHarness(new StoreOptions { MessageCapacity = 1 });
        using var scope = new BindingScope();
        var editor = new TextBox();
        var admissions = new List<DispatchResult>();

        MvuEditBinding<TextBox, FormModel, FormMsg> binding = scope.Add(
            MvuEditBinding<TextBox, FormModel, FormMsg>.Attach(
                editor,
                TextBox.TextProperty,
                harness.Store,
                Options("text") with { OnAdmissionChanged = admissions.Add }));

        // 占满队列，使编辑消息无法立即接纳。
        harness.Store.TryDispatch(new FormMsg.Increment());

        editor.Text = "draft";

        Assert.True(binding.Channel.HasPendingEdit);
        Assert.Equal(DispatchResult.Overloaded, admissions[^1]);

        harness.Pump();

        Assert.False(binding.Channel.HasPendingEdit);
        Assert.Equal("draft", harness.Store.Model.Text);
        Assert.True(binding.Flush());
    }

    [AvaloniaFact]
    public void FlushSubmitsBeforeSaveCommand()
    {
        using var harness = new AvaloniaHarness(new StoreOptions { MessageCapacity = 4 });
        using var scope = new BindingScope();
        var editor = new TextBox();

        MvuEditBinding<TextBox, FormModel, FormMsg> binding = scope.Add(
            MvuEditBinding<TextBox, FormModel, FormMsg>.Attach(
                editor,
                TextBox.TextProperty,
                harness.Store,
                Options("text")));

        // 先占一条消息，编辑消息排队但仍在容量内。
        harness.Store.TryDispatch(new FormMsg.Increment());
        editor.Text = "pending";
        Assert.False(binding.Channel.HasPendingEdit);

        // 保存命令前的 Flush 保证编辑消息先于保存进入队列。
        Assert.True(binding.Flush());
        harness.Store.TryDispatch(new FormMsg.Increment());

        harness.Pump();

        Assert.Equal("pending", harness.Store.Model.Text);
        Assert.Equal(2, harness.Store.Model.Count);
    }
}
