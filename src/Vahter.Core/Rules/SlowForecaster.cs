using Vahter.Core.Actions;
using Vahter.Core.Desktop;
using Vahter.Core.Processes;
using Vahter.Core.Protection;
using Vahter.Core.Usage;

namespace Vahter.Core.Rules;

/// <summary>Говорит, можно ли правилу притормозить работу. Только спрашивает: сами действия ему недоступны.</summary>
/// <param name="policy">Та же строгая политика, что у <see cref="CloseForecaster"/>: программы администратора не трогаем.</param>
/// <param name="priorityOf">Приоритет процесса сейчас, null, если не узнать.</param>
/// <param name="attention">Есть ли для кого ускорять.</param>
/// <param name="sound">У кого идёт звук.</param>
public sealed class SlowForecaster(
    IProtectionPolicy policy, Func<ProcessKey, ProcessPriority?> priorityOf, IScreenAttention attention, ISoundActivity sound)
{
    /// <summary>Причина, которая сама не пройдёт. Спрашивает Windows о каждом процессе, поэтому звать один раз на работу.</summary>
    /// <returns>null, если такой причины нет.</returns>
    public SlowForecast? FindLasting(BackgroundJob job)
    {
        ArgumentNullException.ThrowIfNull(job);

        // Есть смысл, только если тяжёлым остаётся то, что можно тронуть, а не вся работа вместе
        double allowed = 0, usual = 0;
        foreach (var node in job.Members.Where(node => node.Own.CpuPercent > 0))
        {
            if (!policy.Check(node.Key, ProcessAction.SetPriority).Allowed)
                continue;

            allowed += node.Own.CpuPercent;
            if (priorityOf(node.Key) == ProcessPriority.Normal)
                usual += node.Own.CpuPercent;
        }

        return usual >= BackgroundRule.HeavyPercent ? null
            : allowed >= BackgroundRule.HeavyPercent ? SlowForecast.OwnPriority
            : SlowForecast.Protected;
    }

    /// <summary>Можно ли именно сейчас.</summary>
    /// <param name="job">Работа.</param>
    /// <param name="active">Работа, которой принадлежит активное окно, null, если такой нет.</param>
    /// <param name="focus">Что известно об активном окне.</param>
    public SlowForecast Forecast(BackgroundJob job, BackgroundJob? active, FocusSample focus)
    {
        ArgumentNullException.ThrowIfNull(job);

        if (!attention.IsScreenVisible())
            return SlowForecast.NobodyAtScreen;
        if (focus.State == FocusState.Unknown)
            return SlowForecast.FocusUnknown;
        if (active is not null && job.IsPartOf(active))
            return SlowForecast.InUse;
        if (sound.GetProcessIds() is not { } sounding)
            return SlowForecast.SoundUnknown;

        return job.Members.Any(node => sounding.Contains(node.Key.Pid)) ? SlowForecast.Sound : SlowForecast.WouldSlow;
    }
}
