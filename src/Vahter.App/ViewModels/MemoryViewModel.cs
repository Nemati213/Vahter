using CommunityToolkit.Mvvm.ComponentModel;
using Vahter.App.Resources;
using Vahter.App.Shell;
using Vahter.Core.Memory;
using Wpf.Ui.Controls;

namespace Vahter.App.ViewModels;

/// <summary>Полоса памяти внизу и предупреждение о нехватке.</summary>
public sealed partial class MemoryViewModel(TimeProvider time) : ObservableObject
{
    private const int NamedCulprits = 3;

    private readonly Alarm[] _alarms =
    [
        new(pressure => pressure.Physical, PressureLevel.Low, time),
        new(pressure => pressure.Physical, PressureLevel.Critical, time),
        new(pressure => pressure.Commit, PressureLevel.Low, time),
        new(pressure => pressure.Commit, PressureLevel.Critical, time),
    ];

    private bool _isCritical;
    private bool _isShown;
    private bool _isDismissed;

    /// <summary>true: память вот-вот кончится, это должно быть заметно и при свёрнутом окне. false: прошло.</summary>
    public event Action<bool>? CriticalChanged;

    [ObservableProperty]
    public partial string PhysicalText { get; private set; } = "";

    [ObservableProperty]
    public partial double PhysicalPercent { get; private set; }

    [ObservableProperty]
    public partial string CommitText { get; private set; } = "";

    [ObservableProperty]
    public partial double CommitPercent { get; private set; }

    public Notice Warning { get; } = new();

    /// <summary>Код программы, которая заняла больше всех. Имя файла из него не достать.</summary>
    public string? CulpritId { get; private set; }

    public void Update(MemoryStatus memory, MemoryPressure pressure)
    {
        var used = memory.TotalPhysical - memory.AvailablePhysical;
        PhysicalText = Format.Text(Strings.MemoryUsed, Format.Bytes(used), Format.Bytes(memory.TotalPhysical));
        PhysicalPercent = Percent(used, memory.TotalPhysical);
        CommitText = Format.Text(Strings.MemoryUsed, Format.Bytes(memory.CommitTotal), Format.Bytes(memory.CommitLimit));
        CommitPercent = Percent(memory.CommitTotal, memory.CommitLimit);
        UpdateWarning(memory, pressure);
    }

    private void UpdateWarning(MemoryStatus memory, MemoryPressure pressure)
    {
        if (_isShown && !Warning.IsOpen)
            _isDismissed = true;

        var isWorse = false;
        var isNewlyCritical = false;
        foreach (var alarm in _alarms)
        {
            var isNew = alarm.Update(pressure);
            isWorse |= isNew;
            isNewlyCritical |= isNew && alarm.Level == PressureLevel.Critical;
        }

        if (isNewlyCritical)
            CriticalChanged?.Invoke(true);
        else if (_isCritical && pressure.Level != PressureLevel.Critical)
            CriticalChanged?.Invoke(false);
        _isCritical = pressure.Level == PressureLevel.Critical;

        // Закрытое человеком возвращается, если стало хуже или если нехватка давно прошла и началась снова
        if (isWorse || Array.TrueForAll(_alarms, alarm => !alarm.IsRemembered))
            _isDismissed = false;

        _isShown = pressure.Level != PressureLevel.Normal && !_isDismissed;
        if (!_isShown)
        {
            Warning.IsOpen = false;
            return;
        }

        CulpritId = pressure.Culprits.Count > 0 ? pressure.Culprits[0].Program.Id : null;
        var severity = pressure.Level == PressureLevel.Critical ? InfoBarSeverity.Error : InfoBarSeverity.Warning;
        var text = Describe(memory, pressure);
        if (isWorse)
            Warning.Show(severity, text);
        else
            Warning.ShowQuietly(severity, text);
    }

    /// <summary>Сначала то, чего не хватает сильнее, затем второе, если и там плохо, и виновники по первому.</summary>
    private static string Describe(MemoryStatus memory, MemoryPressure pressure)
    {
        var physical = pressure.Physical switch
        {
            PressureLevel.Critical => Strings.PhysicalCritical,
            PressureLevel.Low => Strings.PhysicalLow,
            _ => null,
        };
        var commit = pressure.Commit switch
        {
            PressureLevel.Critical => Strings.CommitCritical,
            PressureLevel.Low => Strings.CommitLow,
            _ => null,
        };
        var isPhysicalFirst = pressure.Main == MemoryShortage.Physical;

        var sentences = new List<string>();
        if (physical is not null)
            sentences.Add(Format.Text(physical, Format.Bytes(memory.AvailablePhysical)));
        if (commit is not null)
            sentences.Insert(isPhysicalFirst ? sentences.Count : 0, Format.Text(commit, Format.Bytes(memory.CommitAvailable)));
        if (pressure.Culprits.Count > 0)
        {
            var names = pressure.Culprits.Take(NamedCulprits)
                .Select(culprit => Format.Text(Strings.NameWithCount, culprit.Program.ImageName, Format.Bytes(culprit.Bytes)));
            sentences.Add(Format.Text(isPhysicalFirst ? Strings.CulpritsPhysical : Strings.CulpritsCommit, string.Join(", ", names)));
        }

        return string.Join(' ', sentences);
    }

    private static double Percent(long used, long total) => total > 0 ? Math.Round(100.0 * used / total) : 0;

    /// <summary>
    /// Один уровень одного показателя. Помнит о себе ещё минуту после того, как всё прошло:
    /// колебания на границе не должны возвращать закрытое предупреждение.
    /// </summary>
    private sealed class Alarm(Func<MemoryPressure, PressureLevel> levelOf, PressureLevel level, TimeProvider time)
    {
        private static readonly TimeSpan MemorySpan = TimeSpan.FromSeconds(60);

        private long? _quietSince;

        public PressureLevel Level { get; } = level;

        public bool IsRemembered { get; private set; }

        /// <returns>true, если началось заново.</returns>
        public bool Update(MemoryPressure pressure)
        {
            if (levelOf(pressure) >= Level)
            {
                var isNew = !IsRemembered;
                IsRemembered = true;
                _quietSince = null;
                return isNew;
            }

            _quietSince ??= time.GetTimestamp();
            if (time.GetElapsedTime(_quietSince.Value) >= MemorySpan)
                IsRemembered = false;
            return false;
        }
    }
}
