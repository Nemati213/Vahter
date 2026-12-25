using Vahter.App.ViewModels;
using Vahter.Core.Memory;
using Vahter.Core.Programs;
using Wpf.Ui.Controls;

namespace Vahter.App.Tests;

public sealed class MemoryWarningTests
{
    private const PressureLevel Normal = PressureLevel.Normal;
    private const PressureLevel Low = PressureLevel.Low;
    private const PressureLevel Critical = PressureLevel.Critical;

    private readonly ManualTime _time = new();
    private readonly List<string> _spoken = [];
    private readonly MemoryViewModel _model;

    public MemoryWarningTests()
    {
        _model = new MemoryViewModel(_time);
        _model.Warning.Announced += _spoken.Add;
    }

    private string Text => _model.Warning.Message;

    [Theory]
    [InlineData(Low, Normal, "Оперативки мало: свободно 1,0 ГБ. Больше всего занимают в оперативке: a.exe (3,0 ГБ)")]
    [InlineData(Critical, Normal, "Оперативка почти исчерпана: свободно 1,0 ГБ. Больше всего занимают в оперативке: a.exe (3,0 ГБ)")]
    [InlineData(Normal, Low, "Подходит предел выделения: осталось 2,0 ГБ. Больше всего выделено: a.exe (3,0 ГБ)")]
    [InlineData(Normal, Critical, "Предел выделения почти исчерпан: осталось 2,0 ГБ. Программы могут начать падать. Больше всего выделено: a.exe (3,0 ГБ)")]
    [InlineData(Critical, Low, "Оперативка почти исчерпана: свободно 1,0 ГБ. Подходит предел выделения: осталось 2,0 ГБ. Больше всего занимают в оперативке: a.exe (3,0 ГБ)")]
    [InlineData(Low, Critical, "Предел выделения почти исчерпан: осталось 2,0 ГБ. Программы могут начать падать. Оперативки мало: свободно 1,0 ГБ. Больше всего выделено: a.exe (3,0 ГБ)")]
    [InlineData(Low, Low, "Подходит предел выделения: осталось 2,0 ГБ. Оперативки мало: свободно 1,0 ГБ. Больше всего выделено: a.exe (3,0 ГБ)")]
    public void Text_names_what_is_short_and_the_worse_one_first(PressureLevel physical, PressureLevel commit, string expected)
    {
        Show(physical, commit);

        Assert.Equal(expected, Text);
        Assert.Equal(physical == Critical || commit == Critical ? InfoBarSeverity.Error : InfoBarSeverity.Warning, _model.Warning.Severity);
        Assert.Equal("id-a", _model.CulpritId);
    }

    [Fact]
    public void Numbers_change_silently_while_the_warning_stays_open()
    {
        Show(Low, Normal);
        var flips = 0;
        _model.Warning.PropertyChanged += (_, e) => flips += e.PropertyName == nameof(_model.Warning.IsOpen) ? 1 : 0;
        Show(Low, Normal, freeGigabytes: 0.9);
        Show(Low, Normal, freeGigabytes: 0.8);

        Assert.Contains("819,2 МБ", Text, StringComparison.Ordinal);
        Assert.Equal(0, flips);
        Assert.Single(_spoken);

        Show(Critical, Normal);
        Assert.Equal(2, _spoken.Count);
    }

    [Theory]
    [InlineData(Critical, Normal, Critical, Low)]
    [InlineData(Low, Critical, Critical, Critical)]
    [InlineData(Low, Low, Low, Critical)]
    public void Dismissed_warning_returns_when_either_level_gets_worse(
        PressureLevel physical, PressureLevel commit, PressureLevel nextPhysical, PressureLevel nextCommit)
    {
        Show(physical, commit);
        Dismiss();
        Show(physical, commit);
        Assert.False(_model.Warning.IsOpen);

        Show(nextPhysical, nextCommit);
        Assert.True(_model.Warning.IsOpen);
        Assert.Equal(2, _spoken.Count);
    }

    [Fact]
    public void Dismissed_warning_ignores_swings_and_is_forgotten_after_a_quiet_minute()
    {
        Show(Low, Normal);
        Dismiss();
        for (var i = 0; i < 5; i++)
        {
            _time.Advance(30);
            Show(Normal, Normal);
            _time.Advance(30);
            Show(Low, Normal);
            Assert.False(_model.Warning.IsOpen);
        }

        Show(Normal, Normal);
        _time.Advance(59);
        Show(Normal, Normal);
        Show(Low, Normal);
        Assert.False(_model.Warning.IsOpen);

        Show(Normal, Normal);
        _time.Advance(60);
        Show(Normal, Normal);
        Show(Low, Normal);
        Assert.True(_model.Warning.IsOpen);
    }

    [Fact]
    public void Swing_between_low_and_critical_does_not_return_it_either()
    {
        Show(Critical, Normal);
        Dismiss();
        Show(Low, Normal);
        _time.Advance(10);
        Show(Critical, Normal);
        Assert.False(_model.Warning.IsOpen);

        // Минуту было легче, а потом стало хуже: это уже новость
        Show(Low, Normal);
        _time.Advance(60);
        Show(Low, Normal);
        Assert.False(_model.Warning.IsOpen);
        Show(Critical, Normal);
        Assert.True(_model.Warning.IsOpen);
    }

    [Fact]
    public void Warning_closed_by_itself_comes_back_without_repeating_aloud()
    {
        Show(Low, Normal);
        Show(Normal, Normal);
        Assert.False(_model.Warning.IsOpen);

        Show(Low, Normal);
        Assert.True(_model.Warning.IsOpen);
        Assert.Single(_spoken);
    }

    private void Dismiss() => _model.Warning.IsOpen = false;

    private void Show(PressureLevel physical, PressureLevel commit, double freeGigabytes = 1)
    {
        const long Gigabyte = 1L << 30;
        var program = new ProgramSummary { Id = "id-a", ImageName = "a.exe", Roots = [], ProcessCount = 1, Total = default };
        _model.Update(
            new MemoryStatus(16 * Gigabyte, (long)(freeGigabytes * Gigabyte), 38 * Gigabyte, 40 * Gigabyte),
            new MemoryPressure(physical, commit, [new MemoryCulprit(program, 3 * Gigabyte)]));
    }
}
