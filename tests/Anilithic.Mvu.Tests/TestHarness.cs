using System.Collections.Immutable;
using Anilithic.Mvu.Diagnostics;
using Anilithic.Mvu.Testing;

namespace Anilithic.Mvu.Tests;

/// <summary>测试用不可变业务状态。</summary>
public sealed record CounterModel(
    int Count = 0,
    string Text = "",
    long Revision = 0,
    int EffectStarts = 0,
    string? LastResult = null,
    string? LastFailureCode = null,
    string? LastCancellationReason = null,
    ImmutableArray<string> Log = default)
{
    public static CounterModel Empty { get; } = new(Log: []);
}

/// <summary>测试用封闭消息集合。</summary>
public abstract record CounterMsg
{
    public sealed record Increment(int By) : CounterMsg;

    public static Increment Once { get; } = new(1);

    public sealed record Edit(string Text, long Revision) : CounterMsg;

    public sealed record RunEffect(EffectRequest<CounterMsg> Request) : CounterMsg;

    public sealed record Completed(string Value) : CounterMsg;

    public sealed record Failed(string Code) : CounterMsg;

    public sealed record Cancelled(CancellationReason Reason) : CounterMsg;

    public sealed record ThrowUpdate : CounterMsg;

    public sealed record PublishModelNull : CounterMsg;
}

/// <summary>测试用纯 Update。</summary>
public static class CounterUpdate
{
    public static Transition<CounterModel, CounterMsg> Apply(CounterModel model, CounterMsg message) =>
        message switch
        {
            CounterMsg.Increment increment => new(model with
            {
                Count = model.Count + increment.By,
                Log = model.Log.Add($"inc:{increment.By}")
            }),

            CounterMsg.Edit edit => new(edit.Revision <= model.Revision
                ? model
                : model with { Text = edit.Text, Revision = edit.Revision }),

            // 转换先提交状态，再返回副作用请求，用于观察“状态先提交、副作用后启动”。
            CounterMsg.RunEffect run => new(
                model with { EffectStarts = model.EffectStarts + 1, Log = model.Log.Add("effect:accepted") },
                run.Request),

            CounterMsg.Completed completed => new(model with
            {
                LastResult = completed.Value,
                Log = model.Log.Add($"done:{completed.Value}")
            }),

            CounterMsg.Failed failed => new(model with { LastFailureCode = failed.Code }),

            CounterMsg.Cancelled cancelled => new(model with
            {
                LastCancellationReason = cancelled.Reason.ToString()
            }),

            CounterMsg.ThrowUpdate => throw new InvalidOperationException("update failed"),

            CounterMsg.PublishModelNull => new(null!),

            _ => throw new ArgumentOutOfRangeException(nameof(message), message, "unknown message")
        };
}

/// <summary>测试夹具：单线程执行上下文、诊断收集与常用操作。</summary>
internal sealed class TestHarness : IDisposable
{
    public TestHarness(StoreOptions? options = null, EffectSupervisor? supervisor = null, CounterModel? initial = null)
    {
        Context = new ManualExecutionContext();
        Store = new Store<CounterModel, CounterMsg>(
            initial ?? CounterModel.Empty,
            CounterUpdate.Apply,
            Context,
            onError: fault => Faults.Add(fault),
            effectSupervisor: supervisor,
            options: options);
    }

    public ManualExecutionContext Context { get; }

    public Store<CounterModel, CounterMsg> Store { get; }

    public List<RuntimeFault> Faults { get; } = [];

    public int Pump(int max = 10_000) => Context.RunPending(max);

    /// <summary>反复执行排队工作在条件成立时返回；异步 Effect 的完成回执也由它驱动。</summary>
    public async Task WaitAndPumpAsync(Func<bool> condition, string description, int timeoutMs = 5000)
    {
        await WaitUntilAsync(
            () =>
            {
                Pump();
                return condition();
            },
            description,
            timeoutMs).ConfigureAwait(false);
    }

    public DispatchResult Send(CounterMsg message)
    {
        DispatchResult result = Store.TryDispatch(message);
        Pump();
        return result;
    }

    public void Dispose() => Store.Dispose();

    public static EffectRequest<CounterMsg> Effect(
        Func<CancellationToken, Task<CounterMsg>> run,
        string key = "test",
        EffectMode mode = EffectMode.Parallel,
        TimeSpan? timeout = null,
        Func<OperationFailure, CounterMsg>? failed = null,
        Func<OperationCancellation, CounterMsg>? cancelled = null)
    {
        return new EffectRequest<CounterMsg>(
            key,
            new Effect<CounterMsg>(run),
            failed ?? (failure => new CounterMsg.Failed(failure.Code)),
            cancelled ?? (cancellation => new CounterMsg.Cancelled(cancellation.Reason)),
            mode,
            timeout);
    }

    public static EffectRequest<CounterMsg> Immediate(string value, string key = "test", EffectMode mode = EffectMode.Parallel) =>
        Effect(_ => Task.FromResult<CounterMsg>(new CounterMsg.Completed(value)), key, mode);

    public static async Task WaitUntilAsync(Func<bool> condition, string description, int timeoutMs = 5000)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTimeOffset.UtcNow > deadline)
                throw new TimeoutException($"等待超时：{description}");

            await Task.Delay(5).ConfigureAwait(false);
        }
    }
}
