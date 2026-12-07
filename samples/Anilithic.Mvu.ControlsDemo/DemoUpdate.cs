using System.Collections.Immutable;

namespace Anilithic.Mvu.ControlsDemo;

/// <summary>演示页面的纯状态转换。</summary>
public static class DemoUpdate
{
    /// <summary>演示加载操作的 key。</summary>
    public const string LoadKey = "demo-load";

    /// <summary>计算新状态与副作用。</summary>
    /// <param name="model">当前状态。</param>
    /// <param name="message">消息。</param>
    /// <returns>新状态与可选的副作用。</returns>
    public static Transition<DemoModel, DemoMsg> Apply(DemoModel model, DemoMsg message) =>
        message switch
        {
            DemoMsg.ResetDemo => new(DemoModel.Empty with
            {
                Form = DemoModel.Empty.Form with
                {
                    // 程序重置也推进字段版本，编辑绑定才会把空文本写回控件。
                    NameRevision = model.Form.NameRevision + 1,
                    LastAction = "重置演示状态"
                }
            }),

            DemoMsg.Increment(var delta) => new(SetAction(
                model with { Counter = model.Counter with { Count = model.Counter.Count + delta } },
                delta >= 0 ? $"加 {delta}" : $"减 {-delta}")),

            DemoMsg.ResetCounter => new(SetAction(
                model with { Counter = model.Counter with { Count = 0, Volume = 30 } },
                "重置计数与音量")),

            DemoMsg.CheckToggled(var value) => new(SetAction(
                model with { Counter = model.Counter with { IsChecked = value } },
                value ? "勾选" : "取消勾选")),

            DemoMsg.VolumeChanged(var value) => new(SetAction(
                value == model.Counter.Volume
                    ? model
                    : model with { Counter = model.Counter with { Volume = value } },
                $"音量 {value:0}")),

            DemoMsg.NameEdited(var text, var revision) => new(
                revision <= model.Form.NameRevision
                    ? model
                    : model with
                    {
                        Form = model.Form with { Name = text, NameRevision = revision }
                    }),

            DemoMsg.NameCommitted => new(SetAction(
                model,
                string.IsNullOrEmpty(model.Form.Name) ? "回车提交（空）" : $"回车提交：{model.Form.Name}")),

            DemoMsg.ColorChanged(var color) => new(SetAction(
                model with { Form = model.Form with { Color = color } },
                $"颜色 {color}")),

            DemoMsg.ModeChanged(var mode) => new(SetAction(
                model with { Form = model.Form with { Mode = mode } },
                $"模式 {mode}")),

            DemoMsg.TabChanged(var index) => new(SetAction(
                index == model.Form.TabIndex
                    ? model
                    : model with { Form = model.Form with { TabIndex = index } },
                $"标签页 {index + 1}")),

            DemoMsg.AddItem => new(AddItem(model)),

            DemoMsg.RemoveSelected => new(RemoveSelected(model)),

            DemoMsg.ShuffleItems => new(SetAction(
                model with
                {
                    List = model.List with
                    {
                        Items = model.List.Items.Length <= 1
                            ? model.List.Items
                            : [.. model.List.Items.Skip(1), model.List.Items[0]]
                    }
                },
                "轮换顺序")),

            DemoMsg.RenameSelected(var title) => new(RenameSelected(model, title)),

            DemoMsg.ItemSelected(var id) => new(SetAction(
                id == model.List.SelectedId
                    ? model
                    : model with { List = model.List with { SelectedId = id } },
                id is null ? "清除选中" : "选中条目")),

            DemoMsg.DragMoved(var x, var y) => new(model with
            {
                Drag = model.Drag with
                {
                    X = Math.Clamp(x, 0, DragPad.Width - DragPad.Thumb),
                    Y = Math.Clamp(y, 0, DragPad.Height - DragPad.Thumb),
                    LastGesture = $"拖动 ({x:0},{y:0})"
                }
            }),

            DemoMsg.DragEnded(var gesture) => new(model with
            {
                Drag = model.Drag with
                {
                    LastGesture = gesture,
                    Log = AppendLog(model.Drag.Log, gesture)
                }
            }),

            DemoMsg.DoubleClicked => new(model with
            {
                Drag = model.Drag with
                {
                    DoubleClicks = model.Drag.DoubleClicks + 1,
                    LastGesture = "双击",
                    Log = AppendLog(model.Drag.Log, "双击目标")
                }
            }),

            DemoMsg.LoadRequested(var slow) => StartLoad(model, slow),

            DemoMsg.LoadSucceeded(var id, var result) => new(
                id == model.Work.RequestId
                    ? model with
                    {
                        Work = model.Work with
                        {
                            IsLoading = false,
                            Result = result,
                            Error = null,
                            TimeoutNote = null
                        }
                    }
                    : model),

            DemoMsg.LoadFailed(var id, var error) => new(
                id == model.Work.RequestId
                    ? model with
                    {
                        Work = model.Work with { IsLoading = false, Error = error }
                    }
                    : model),

            DemoMsg.LoadCancelled(var id, var reason) => new(
                id == model.Work.RequestId
                    ? model with
                    {
                        Work = model.Work with
                        {
                            IsLoading = false,
                            Error = $"已取消（{reason}）"
                        }
                    }
                    : model),

            DemoMsg.FailBusiness => new(SetAction(
                model with
                {
                    Work = model.Work with { Error = "演示业务失败：数据校验未通过（可重试）。" }
                },
                "触发业务失败")),

            DemoMsg.ClearError => new(SetAction(
                model with { Work = model.Work with { Error = null } },
                "清除错误")),

            DemoMsg.BreakBindingToggled(var value) => new(SetAction(
                model with { Work = model.Work with { BreakBinding = value } },
                value ? "破坏值绑定" : "恢复值绑定")),

            DemoMsg.ToggleDetails => new(SetAction(
                model with { Layout = model.Layout with { ShowDetails = !model.Layout.ShowDetails } },
                "切换详情区域")),

            DemoMsg.TogglePopup => new(SetAction(
                model with { Layout = model.Layout with { ShowPopup = !model.Layout.ShowPopup } },
                model.Layout.ShowPopup ? "关闭浮层" : "打开浮层")),

            DemoMsg.AdvancedToggled(var value) => new(SetAction(
                model with { Layout = model.Layout with { ShowAdvanced = value } },
                value ? "展开高级选项" : "折叠高级选项")),

            DemoMsg.ResizeLeft(var delta) => new(SetAction(
                model with
                {
                    Layout = model.Layout with
                    {
                        LeftWidth = Math.Clamp(model.Layout.LeftWidth + delta, 180, 420)
                    }
                },
                $"左栏 {Math.Clamp(model.Layout.LeftWidth + delta, 180, 420):0}")),

            _ => throw new ArgumentOutOfRangeException(nameof(message), message, "未知消息。")
        };

    private static DemoModel SetAction(DemoModel model, string action) =>
        model with { Form = model.Form with { LastAction = action } };

    private static DemoModel AddItem(DemoModel model)
    {
        var item = new DemoItem(Guid.NewGuid(), $"演示条目 {model.List.NextIndex}");
        return SetAction(
            model with
            {
                List = model.List with
                {
                    Items = model.List.Items.Add(item),
                    NextIndex = model.List.NextIndex + 1
                }
            },
            $"追加 {item.Title}");
    }

    private static DemoModel RemoveSelected(DemoModel model)
    {
        if (model.List.SelectedId is not { } id)
            return SetAction(model, "删除（未选中）");

        return SetAction(
            model with
            {
                List = model.List with
                {
                    Items = model.List.Items.RemoveAll(item => item.Id == id),
                    SelectedId = null
                }
            },
            "删除选中条目");
    }

    private static DemoModel RenameSelected(DemoModel model, string title)
    {
        if (model.List.SelectedId is not { } id)
            return SetAction(model, "重命名（未选中）");

        int index = model.List.Items.IndexOf(model.List.Items.First(item => item.Id == id));
        return SetAction(
            model with
            {
                List = model.List with
                {
                    Items = model.List.Items.SetItem(index, model.List.Items[index] with { Title = title })
                }
            },
            $"重命名为 {title}");
    }

    private static Transition<DemoModel, DemoMsg> StartLoad(DemoModel model, bool slow)
    {
        long requestId = model.Work.RequestId + 1;
        int delayMs = slow ? 3000 : 900;

        var next = model with
        {
            Work = model.Work with
            {
                IsLoading = true,
                RequestId = requestId,
                Result = null,
                Error = null,
                TimeoutNote = slow ? "超时预算 800 ms" : "超时预算 5 s"
            }
        };

        var effect = new EffectRequest<DemoMsg>(
            Key: LoadKey,
            Run: async cancellationToken =>
            {
                await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
                return new DemoMsg.LoadSucceeded(
                    requestId,
                    $"请求 #{requestId} 完成（{(slow ? "慢速" : "正常")}，{delayMs} ms）");
            },
            Failed: failure => new DemoMsg.LoadFailed(
                requestId, $"{failure.Kind}：{failure.UserMessage}"),
            Cancelled: cancellation => new DemoMsg.LoadCancelled(requestId, cancellation.Reason),
            Mode: EffectMode.Latest,
            Timeout: slow ? TimeSpan.FromMilliseconds(800) : TimeSpan.FromSeconds(5));

        return new(next, effect);
    }

    private static ImmutableArray<string> AppendLog(ImmutableArray<string> log, string entry)
    {
        ImmutableArray<string> next = log.IsDefault ? [] : log.Add(entry);
        return next.Length <= 8 ? next : [.. next.Skip(next.Length - 8)];
    }
}
