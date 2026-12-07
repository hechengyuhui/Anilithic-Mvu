using System.Collections.Immutable;

namespace Anilithic.Mvu.Sample.Desktop.Search;

/// <summary>搜索服务契约。由应用实现并通过构造参数传入 Update。</summary>
public interface ISearchService
{
    /// <summary>按查询文本读取结果。</summary>
    /// <param name="query">查询文本。</param>
    /// <param name="cancellationToken">合作取消令牌。</param>
    /// <returns>结果条目。</returns>
    Task<IReadOnlyList<SearchItem>> SearchAsync(string query, CancellationToken cancellationToken);
}

/// <summary>示例用搜索服务：延迟返回固定数据集，查询 "error" 时模拟失败。</summary>
public sealed class FakeSearchService : ISearchService
{
    private static readonly SearchItem[] Catalog =
    [
        new(Guid.Parse("11111111-1111-1111-1111-111111111111"), "不可变 Model 与纯 Update"),
        new(Guid.Parse("22222222-2222-2222-2222-222222222222"), "按业务键同步列表"),
        new(Guid.Parse("33333333-3333-3333-3333-333333333333"), "强类型属性绑定"),
        new(Guid.Parse("44444444-4444-4444-4444-444444444444"), "Effect 终态与取消"),
        new(Guid.Parse("55555555-5555-5555-5555-555555555555"), "局部错误边界与恢复")
    ];

    /// <inheritdoc />
    public async Task<IReadOnlyList<SearchItem>> SearchAsync(
        string query, CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(80), cancellationToken).ConfigureAwait(false);

        if (string.Equals(query, "error", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("示例服务返回的数据无效。");

        if (string.IsNullOrWhiteSpace(query))
            return Catalog;

        return [.. Catalog.Where(item =>
            item.Title.Contains(query, StringComparison.OrdinalIgnoreCase))];
    }
}
