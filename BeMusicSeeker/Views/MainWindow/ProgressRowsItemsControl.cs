#nullable enable

using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BeMusicSeeker.ViewModels;

namespace BeMusicSeeker.Views;

/// <summary>通常の進捗行を差分反映し、同じ操作のボタンとその入力状態を保持します。</summary>
internal sealed class ProgressRowsItemsControl : ItemsControl
{
    /// <summary>Hubが現在の通知から構成した表示行のプロパティです。</summary>
    public static readonly DependencyProperty RowsProperty = DependencyProperty.Register(nameof(Rows),
        typeof(IReadOnlyList<OperationProgressRow>), typeof(ProgressRowsItemsControl),
        new PropertyMetadata(null, (sender, args) =>
            ((ProgressRowsItemsControl)sender).ApplyRows((IReadOnlyList<OperationProgressRow>?)args.NewValue ?? [])));

    private readonly ObservableCollection<ContentPresenter> presenters = [];

    /// <summary>固定の項目一覧に、現在の行を表示する要素を並べます。</summary>
    public ProgressRowsItemsControl() => ItemsSource = presenters;

    /// <summary>表示する行の順序と内容です。</summary>
    public IReadOnlyList<OperationProgressRow> Rows
    {
        get => (IReadOnlyList<OperationProgressRow>?)GetValue(RowsProperty) ?? [];
        set => SetValue(RowsProperty, value);
    }

    /// <summary>現在の行の実体が所有する、表示と同じ取消対象だけを取得します。</summary>
    internal OperationProgressRow? GetCancellationRow(Button button)
    {
        return button.IsEnabled && button.IsVisible
            && ContainerFromElement(this, button) is ContentPresenter { Content: OperationProgressRow current } presenter
            && presenters.Contains(presenter) && current.CanCancel
            && button.DataContext is OperationProgressRow displayed && current.HasSameInteraction(displayed)
            ? current : null;
    }

    private void ApplyRows(IReadOnlyList<OperationProgressRow> rows)
    {
        var nextByKey = rows.ToDictionary(row => row.Key);
        var retained = new Dictionary<string, ContentPresenter>();
        for (int i = presenters.Count - 1; i >= 0; i--)
        {
            ContentPresenter presenter = presenters[i];
            var current = (OperationProgressRow)presenter.Content;
            if (nextByKey.TryGetValue(current.Key, out OperationProgressRow? next) && current.HasSameInteraction(next))
            {
                retained.Add(current.Key, presenter);
            }
            else
            {
                presenters.RemoveAt(i);
                // 終了・取消不可・実行交代で古いボタンの押下を破棄します。
                if (presenter.IsMouseCaptureWithin) { Mouse.Capture(null); }
            }
        }

        for (int i = 0; i < rows.Count; i++)
        {
            OperationProgressRow next = rows[i];
            if (!retained.TryGetValue(next.Key, out ContentPresenter? presenter))
            {
                presenters.Insert(i, new ContentPresenter { ContentTemplate = ItemTemplate, Content = next });
                continue;
            }

            if (!ReferenceEquals(presenters[i], presenter)) { presenters.Move(presenters.IndexOf(presenter), i); }
            // 明示した同じテンプレートで内容だけを更新し、ボタンを再生成させません。
            if (!Equals(presenter.Content, next)) { presenter.Content = next; }
        }
    }
}
