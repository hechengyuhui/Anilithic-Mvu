using Avalonia;
using Avalonia.Controls;

namespace Anilithic.Mvu.Avalonia.Tests;

/// <summary>验证 Avalonia 属性可观察流行为的基础探针，供绑定实现参考。</summary>
public sealed class ObservableProbeTests
{
    private sealed class Observer<T>(Action<T> onNext) : IObserver<T>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(T value) => onNext(value);
    }

    [AvaloniaFact]
    public void TextBoxObservableEmitsOnAssignment()
    {
        var box = new TextBox();
        var seen = new List<string?>();

        using IDisposable subscription = box.GetObservable(TextBox.TextProperty)
            .Subscribe(new Observer<string?>(seen.Add));

        box.Text = "abc";

        Assert.Contains("abc", seen);
    }
}
