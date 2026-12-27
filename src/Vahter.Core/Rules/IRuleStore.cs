namespace Vahter.Core.Rules;

/// <summary>Правила на диске. Можно вызывать из любого потока.</summary>
public interface IRuleStore
{
    RuleSet Get();

    /// <returns>false, если записать не вышло. Тогда действуют прежние правила.</returns>
    bool TrySet(RuleSet rules);
}

/// <summary>Что сработало в пробном режиме. Можно вызывать из любого потока.</summary>
public interface IRuleLog
{
    /// <summary>Не бросает исключений.</summary>
    void Write(RuleTrigger trigger);

    /// <summary>Последние, свежие первыми.</summary>
    IReadOnlyList<RuleTrigger> ReadRecent(int count);
}
