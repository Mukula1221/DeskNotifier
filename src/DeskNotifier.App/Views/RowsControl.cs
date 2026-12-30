using Avalonia.Controls;
using Avalonia.Controls.Templates;

namespace DeskNotifier.App.Views;

/// <summary>通知清單用的 <see cref="ItemsControl"/>：捲出畫面的那一列，裡面的按鈕、圖示留給下一則用，只換資料。</summary>
/// <remarks>
/// Avalonia 12.2.2 的回收只留下最外面的容器，內容整個丟掉重建。就算留著，離開邏輯樹時每個物件的樣式也都作廢，回來要全部重套。
/// 這樣一列要 12 ms，捲快一點一格要換好幾列，就會卡。所以內容的邏輯上層是清單自己，一直不離開，捲動時只換畫面上的位置，一列約 1 ms。
/// 內容會換成別則的，不是跟著資料變的樣子（例如程式自己加的 class）會留到下一則身上，要自己拿掉。
/// </remarks>
internal sealed class RowsControl : ItemsControl
{
    // 不寫的話樣式會找 RowsControl，ItemsControl 的樣板和樣式都用不到
    protected override Type StyleKeyOverride => typeof(ItemsControl);

    // 分段的標題和通知長得不一樣，分開回收
    protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey)
    {
        recycleKey = item?.GetType();
        return true;
    }

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) => new Row();

    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        var row = (Row)container;
        if (row.Content is { } content)
        {
            content.DataContext = item;
            return;
        }

        content = this.FindDataTemplate(item)?.Build(item) ?? throw new InvalidOperationException($"清單沒有 {item?.GetType().Name} 的樣板。");
        content.DataContext = item;
        LogicalChildren.Add(content);
        row.Content = content;
    }

    // 內容留著，等下一則換資料
    protected override void ClearContainerForItemOverride(Control container)
    {
    }

    /// <summary>一列的容器。內容只放進畫面，不當邏輯上的下層。</summary>
    private sealed class Row : Control
    {
        private Control? _content;

        public Control? Content
        {
            get => _content;
            set
            {
                _content = value;
                if (value is not null) VisualChildren.Add(value);
            }
        }
    }
}
