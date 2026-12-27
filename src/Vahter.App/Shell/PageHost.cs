using System.Collections;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;

namespace Vahter.App.Shell;

/// <summary>
/// Отключает страницу от отрисовки, пока её не видно. Просто скрытая страница продолжает держать готовые картинки
/// своего текста, около 2 МБ каждая. Сама страница остаётся целой: прокрутка, выбор и введённое не теряются.
/// </summary>
[ContentProperty(nameof(Page))]
public sealed class PageHost : FrameworkElement
{
    private bool _isShown;

    public PageHost() => IsVisibleChanged += (_, _) => Update();

    public UIElement? Page
    {
        get;
        set
        {
            if (ReferenceEquals(field, value))
                return;
            if (field is not null)
            {
                Detach(field);
                RemoveLogicalChild(field);
            }

            field = value;

            // Логически страница внутри всегда: отсюда она берёт данные, стили и тему, даже когда скрыта
            AddLogicalChild(value);
            Update();
        }
    }

    protected override int VisualChildrenCount => _isShown ? 1 : 0;

    protected override IEnumerator LogicalChildren => (Page is null ? [] : new[] { Page }).GetEnumerator();

    protected override Visual GetVisualChild(int index) =>
        _isShown && index == 0 ? Page! : throw new ArgumentOutOfRangeException(nameof(index));

    protected override Size MeasureOverride(Size availableSize)
    {
        if (!_isShown)
            return default;
        Page!.Measure(availableSize);
        return Page.DesiredSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_isShown)
            Page!.Arrange(new Rect(finalSize));
        return finalSize;
    }

    private void Update()
    {
        if (Page is null || IsVisible == _isShown)
            return;

        if (IsVisible)
        {
            _isShown = true;
            AddVisualChild(Page);
            Page.Visibility = Visibility.Visible;
        }
        else
        {
            Detach(Page);
        }

        InvalidateMeasure();
    }

    private void Detach(UIElement page)
    {
        if (!_isShown)
            return;
        _isShown = false;

        // Отключённой странице WPF уже не сообщит, что её не видно, и она считала бы себя видимой
        page.Visibility = Visibility.Collapsed;
        RemoveVisualChild(page);
    }
}
