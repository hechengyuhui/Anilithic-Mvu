using System.Collections.Immutable;
using Anilithic.Mvu.Testing;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;

[assembly: AvaloniaTestApplication(typeof(Anilithic.Mvu.Avalonia.Tests.TestAppBuilder))]

namespace Anilithic.Mvu.Avalonia.Tests;

/// <summary>headless 测试应用构建器。</summary>
public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<TestApplication>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
}

/// <summary>测试用空应用。</summary>
public sealed class TestApplication : Application
{
}

/// <summary>测试用不可变业务状态。</summary>
public sealed record FormModel(
    string Text = "",
    long Revision = 0,
    int Count = 0,
    bool Loading = false,
    string? LastResult = null,
    ImmutableArray<Item> Items = default)
{
    public static FormModel Empty { get; } = new(Items: []);
}

/// <summary>测试用条目。</summary>
public sealed record Item(Guid Id, string Title);

/// <summary>测试用封闭消息集合。</summary>
public abstract record FormMsg
{
    public sealed record Edit(string Text, long Revision) : FormMsg;

    public sealed record Replay(string Text, long Revision) : FormMsg;

    public sealed record ResetText(string Text, long Revision) : FormMsg;

    public sealed record Increment : FormMsg;

    public sealed record ToggleLoading : FormMsg;

    public sealed record SetItems(ImmutableArray<Item> Items) : FormMsg;

    public sealed record Completed(string Value) : FormMsg;

    public sealed record RunEffect(EffectRequest<FormMsg> Request) : FormMsg;
}

/// <summary>测试用纯 Update。</summary>
public static class FormUpdate
{
    public static Transition<FormModel, FormMsg> Apply(FormModel model, FormMsg message) =>
        message switch
        {
            FormMsg.Edit edit => new(edit.Revision <= model.Revision
                ? model
                : model with { Text = edit.Text, Revision = edit.Revision }),

            // 强制写回旧版本，用于检查回执过滤。
            FormMsg.Replay replay => new(model with { Text = replay.Text, Revision = replay.Revision }),

            // 程序重置：推进版本并写入新文本。
            FormMsg.ResetText reset => new(model with { Text = reset.Text, Revision = reset.Revision }),

            FormMsg.Increment => new(model with { Count = model.Count + 1 }),

            FormMsg.ToggleLoading => new(model with { Loading = !model.Loading }),

            FormMsg.SetItems items => new(model with { Items = items.Items }),

            FormMsg.Completed completed => new(model with { LastResult = completed.Value }),

            FormMsg.RunEffect run => new(model, run.Request),

            _ => throw new ArgumentOutOfRangeException(nameof(message), message, "unknown message")
        };
}

/// <summary>测试夹具。</summary>
internal sealed class AvaloniaHarness : IDisposable
{
    public AvaloniaHarness(StoreOptions? options = null, FormModel? initial = null)
    {
        Context = new ManualExecutionContext();
        Store = new Store<FormModel, FormMsg>(
            initial ?? FormModel.Empty,
            FormUpdate.Apply,
            Context,
            onError: fault => Faults.Add(fault),
            options: options);
    }

    public ManualExecutionContext Context { get; }

    public Store<FormModel, FormMsg> Store { get; }

    public List<Diagnostics.RuntimeFault> Faults { get; } = [];

    public int Pump() => Context.RunPending();

    public DispatchResult Send(FormMsg message)
    {
        DispatchResult result = Store.TryDispatch(message);
        Pump();
        return result;
    }

    public void Dispose() => Store.Dispose();
}
