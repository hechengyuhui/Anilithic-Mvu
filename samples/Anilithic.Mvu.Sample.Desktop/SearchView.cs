using Anilithic.Mvu.Avalonia;
using Anilithic.Mvu.Sample.Desktop.Search;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace Anilithic.Mvu.Sample.Desktop;

/// <summary>搜索页面视图：用声明式控件构建，由 MVU 状态驱动。</summary>
public sealed class SearchView : MvuView<SearchModel, SearchMsg>
{
    /// <summary>创建页面视图。</summary>
    /// <param name="store">页面 Store。</param>
    public SearchView(Store<SearchModel, SearchMsg> store)
        : base(store)
    {
    }

    /// <inheritdoc />
    protected override Control Build(BindingScope bindings)
    {
        var list = new ListBox
        {
            ItemTemplate = new FuncDataTemplate<SearchItem>(
                static (item, _) => new TextBlock
                {
                    Text = item.Title,
                    VerticalAlignment = VerticalAlignment.Center
                },
                supportsRecycling: true)
        };

        var listBoundary = bindings.Add(new ErrorBoundary(
            "search",
            "results",
            Store.ExecutionContext,
            static fault => MvuAvaloniaDiagnostics.Report(fault.Stage, fault.Code, fault.Message, fault.Exception)));

        var projection = bindings.Add(new ListBinding<SearchItem, Guid>(
            list,
            static item => item.Id,
            scheduler: Store.Options.Scheduler,
            errorBoundary: listBoundary));

        projection.Selected += id =>
            Store.TryDispatch(new SearchMsg.SelectionChanged(id));

        projection.Deselected += () =>
            Store.TryDispatch(new SearchMsg.SelectionChanged(null));

        bindings.Add(Store.Subscribe(model =>
        {
            projection.Offer(model.Items);

            if (model.SelectedId is { } selectedId)
                projection.Select(selectedId);
            else
                projection.ClearSelection();
        }));

        var editor = new TextBox
        {
            PlaceholderText = "输入关键词后回车；输入 error 可查看失败状态",
            Margin = new Thickness(0, 0, 8, 0)
        };

        var edit = bindings.Add(MvuEditBinding<TextBox, SearchModel, SearchMsg>.Attach(
            editor,
            TextBox.TextProperty,
            Store,
            new EditChannelOptions<SearchModel, SearchMsg>
            {
                ReadModelText = static model => model.Query,
                ReadModelRevision = static model => model.QueryRevision,
                CreateEditMessage = static (text, revision) => new SearchMsg.QueryEdited(text, revision),
                // MvuEditBinding.Attach 会用具体控件覆盖以下两项。
                ReadControlText = static () => null,
                WriteControl = static _ => { },
                CoalesceKey = "query",
                OnAdmissionChanged = static result =>
                    System.Diagnostics.Trace.WriteLine($"编辑接纳：{result}")
            }));

        void Search()
        {
            // 保存类命令前先提交仍在缓冲中的编辑消息，保持队列顺序。
            edit.Flush();
            Store.TryDispatch(SearchMsg.SearchRequested.Instance);
        }

        var searchButton = new Button { Content = "搜索", MinWidth = 96, MinHeight = 36 };
        EventHandler<RoutedEventArgs?> clicked = (_, _) => Search();
        searchButton.Click += clicked;
        bindings.Add(new ActionDisposable(() => searchButton.Click -= clicked));

        EventHandler<KeyEventArgs?> keyDown = (_, e) =>
        {
            if (e is null || e.Key != Key.Enter)
                return;

            Search();
            e.Handled = true;
        };
        editor.KeyDown += keyDown;
        bindings.Add(new ActionDisposable(() => editor.KeyDown -= keyDown));

        var status = new TextBlock { Margin = new Thickness(0, 8, 0, 8) };
        status.BindMvu(
            TextBlock.TextProperty,
            Store,
            static model => model.IsLoading,
            static loading => loading ? "搜索中…" : "就绪",
            bindings);

        var count = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right };
        count.BindMvu(
            TextBlock.TextProperty,
            Store,
            static model => model.Items.Length,
            static length => $"共 {length} 项",
            bindings);

        var error = new TextBlock
        {
            Foreground = Brushes.IndianRed,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        };
        error.BindMvu(
            TextBlock.TextProperty,
            Store,
            static model => model.ErrorMessage,
            static message => message ?? "",
            bindings);

        var toolbar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(0, 0, 0, 8)
        };
        toolbar.Children.Add(editor);
        toolbar.Children.Add(searchButton);
        Grid.SetColumn(searchButton, 1);

        var statusRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        statusRow.Children.Add(status);
        statusRow.Children.Add(count);
        Grid.SetColumn(count, 1);

        var layout = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto"),
            Margin = new Thickness(16)
        };

        var hint = new TextBlock
        {
            Text = "输入或修改关键词后按回车搜索；结果按业务键增量同步到原生列表。",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        };

        var rows = new Control[] { hint, toolbar, error, list, statusRow };
        for (int i = 0; i < rows.Length; i++)
        {
            layout.Children.Add(rows[i]);
            Grid.SetRow(rows[i], i);
        }

        return layout;
    }
}
