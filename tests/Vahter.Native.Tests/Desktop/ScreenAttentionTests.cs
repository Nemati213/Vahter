using Vahter.Native.Desktop;
using Windows.Win32.UI.Shell;

namespace Vahter.Native.Tests.Desktop;

public sealed class ScreenAttentionTests
{
    [Theory]
    [InlineData(1, false)] // заблокирован, заставка или другой пользователь
    [InlineData(2, true)] // обычное приложение на весь экран
    [InlineData(3, false)] // игра на весь экран
    [InlineData(4, false)] // показ слайдов
    [InlineData(5, true)] // обычная работа
    [InlineData(6, true)]
    [InlineData(7, true)]
    [InlineData(0, false)] // такого Windows не обещала
    [InlineData(8, false)]
    public void Window_is_not_shown_where_nobody_would_see_it(int state, bool expected) =>
        Assert.Equal(expected, ScreenAttention.IsVisibleIn((QUERY_USER_NOTIFICATION_STATE)state));

    [Fact]
    public void Idle_time_survives_the_wrap_of_the_windows_clock()
    {
        Assert.Equal(TimeSpan.FromSeconds(7), ScreenAttention.Between(1000, 8000));
        Assert.Equal(TimeSpan.FromMilliseconds(300), ScreenAttention.Between(uint.MaxValue - 99, 200));

        // Клавишу нажали между двумя вопросами
        Assert.Equal(TimeSpan.Zero, ScreenAttention.Between(8000, 7990));
    }

    [Fact]
    public void Real_screen_gives_an_answer()
    {
        // Каким он будет, зависит от человека за компьютером. Важно, что вопрос не роняет Vahter
        var attention = new ScreenAttention();
        Assert.IsType<bool>(attention.CanSeeWarning());
    }
}
