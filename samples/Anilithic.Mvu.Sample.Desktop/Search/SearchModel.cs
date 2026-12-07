using System.Collections.Immutable;

namespace Anilithic.Mvu.Sample.Desktop.Search;

/// <summary>业务条目。</summary>
public sealed record SearchItem(Guid Id, string Title);

/// <summary>搜索页面状态。</summary>
public sealed record SearchModel(
    string Query,
    ImmutableArray<SearchItem> Items,
    Guid? SelectedId,
    bool IsLoading,
    long RequestId,
    string? ErrorMessage,
    long QueryRevision = 0)
{
    /// <summary>初始空状态。</summary>
    public static SearchModel Empty { get; } =
        new("", [], null, false, 0, null);
}
