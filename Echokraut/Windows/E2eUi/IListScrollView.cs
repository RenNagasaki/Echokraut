namespace Echokraut.Windows.E2eUi;

/// <summary>
/// A recycled list as the E2E stage <c>ui</c> reads and scrolls it (control kind
/// <see cref="Services.OwnedWindowControlKind.List"/>). Read at probe time; <see cref="ScrollTo"/> clamps to the
/// rows that exist, so <c>int.MaxValue</c> means "the end".
/// </summary>
internal interface IListScrollView
{
    int Total { get; }
    int FirstVisible { get; }
    int VisibleRows { get; }
    void ScrollTo(int firstRow);
}
