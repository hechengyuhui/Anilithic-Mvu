using System.Collections.Immutable;
using Anilithic.Mvu.Avalonia;

namespace Anilithic.Mvu.Sample.Desktop.Search;

/// <summary>搜索页面的纯状态转换与 Store 装配。</summary>
public static class SearchFeature
{
    /// <summary>创建页面 Store。</summary>
    /// <param name="service">搜索服务。</param>
    /// <param name="scheduler">宿主窗口的共享 UI 工作调度器。</param>
    /// <param name="supervisor">应用级任务额度。</param>
    /// <param name="executionContext">执行上下文；为 <see langword="null"/> 时使用 UI 线程 Dispatcher。</param>
    /// <param name="onError">诊断回调。</param>
    /// <returns>页面 Store。</returns>
    public static Store<SearchModel, SearchMsg> CreateStore(
        ISearchService service,
        UiWorkScheduler? scheduler = null,
        EffectSupervisor? supervisor = null,
        IExecutionContext? executionContext = null,
        Action<Diagnostics.RuntimeFault>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(service);

        var context = executionContext ?? new DispatcherAdapter();

        return new Store<SearchModel, SearchMsg>(
            SearchModel.Empty,
            CreateUpdate(service),
            context,
            onError: onError,
            effectSupervisor: supervisor,
            options: new StoreOptions { Scheduler = scheduler });
    }

    /// <summary>创建纯 Update。</summary>
    /// <param name="service">搜索服务。</param>
    /// <returns>状态转换函数。</returns>
    public static Update<SearchModel, SearchMsg> CreateUpdate(ISearchService service) =>
        (model, message) => message switch
        {
            SearchMsg.QueryEdited(var text, var revision) => new(
                revision <= model.QueryRevision
                    ? model
                    : model with { Query = text, QueryRevision = revision }),

            SearchMsg.SearchRequested => StartSearch(model, service),

            SearchMsg.SearchSucceeded(var id, var items) => new(
                id == model.RequestId
                    ? model with
                    {
                        Items = [.. items],
                        SelectedId = null,
                        IsLoading = false,
                        ErrorMessage = null
                    }
                    : model),

            SearchMsg.SearchFailed(var id, var error) => new(
                id == model.RequestId
                    ? model with { IsLoading = false, ErrorMessage = error }
                    : model),

            SearchMsg.SearchCancelled(var id, _) => new(
                id == model.RequestId
                    ? model with { IsLoading = false }
                    : model),

            SearchMsg.SelectionChanged(var id) => new(
                id == model.SelectedId ? model : model with { SelectedId = id }),

            _ => throw new ArgumentOutOfRangeException(nameof(message), message, "未知消息。")
        };

    private static Transition<SearchModel, SearchMsg> StartSearch(
        SearchModel model, ISearchService service)
    {
        long requestId = checked(model.RequestId + 1);
        string query = model.Query;

        var next = model with
        {
            RequestId = requestId,
            IsLoading = true,
            ErrorMessage = null
        };

        var effect = new EffectRequest<SearchMsg>(
            Key: "search",
            Run: async cancellationToken =>
            {
                IReadOnlyList<SearchItem> items = await service
                    .SearchAsync(query, cancellationToken)
                    .ConfigureAwait(false);

                return new SearchMsg.SearchSucceeded(requestId, items);
            },
            Failed: failure => new SearchMsg.SearchFailed(requestId, failure.UserMessage),
            Cancelled: cancellation => new SearchMsg.SearchCancelled(requestId, cancellation.Reason),
            Mode: EffectMode.Latest,
            Timeout: TimeSpan.FromSeconds(6));

        return new(next, effect);
    }
}
