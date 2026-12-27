namespace Vahter.Core.Rules;

/// <summary>Правила на диске. Можно вызывать из любого потока.</summary>
public interface IRuleStore
{
    RuleSet Get();

    /// <returns>false, если записать не вышло. Тогда действуют прежние правила.</returns>
    bool TrySet(RuleSet rules);

    /// <summary>Правка поверх того, что записано сейчас: чужая правка из другого потока не потеряется.</summary>
    /// <returns>false, если записать не вышло. Тогда действуют прежние правила.</returns>
    bool TryUpdate(Func<RuleSet, RuleSet> change);
}

/// <summary>Что сработало и чем кончилось. Можно вызывать из любого потока.</summary>
public interface IRuleLog
{
    /// <summary>Не бросает исключений.</summary>
    void Write(RuleTrigger trigger);

    /// <summary>Последние, свежие первыми.</summary>
    IReadOnlyList<RuleTrigger> ReadRecent(int count);
}
