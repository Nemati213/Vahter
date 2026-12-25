using Vahter.Core.History;

namespace Vahter.Core.Usage;

/// <summary>
/// Готовая прибавка для <see cref="IUsageStore.AddAsync"/>. Не записалась: повторить её же и раньше следующих,
/// второй раз счётчик её не отдаст.
/// </summary>
public sealed record UsageAddition(IReadOnlyList<UsageQuarter> Quarters, UsageProgress Progress);
