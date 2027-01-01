using System.Text.Json;

namespace Vahter.Core.Rules;

/// <summary>Правила в файле JSON. Файл заменяется целиком, поэтому сбой не оставит половину.</summary>
public sealed class JsonRuleStore : IRuleStore
{
    private readonly Lock _gate = new();
    private readonly string _path;

    // null, пока файл не удалось прочитать. Считать его пустым нельзя: первая же запись стёрла бы правила человека
    private RuleSet? _rules;

    public JsonRuleStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _path = Path.GetFullPath(filePath);
    }

    public RuleSet Get()
    {
        lock (_gate)
            return Load() ?? RuleSet.Default;
    }

    public bool TrySet(RuleSet rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        lock (_gate)
        {
            if (Load() is null || !TrySave(rules))
                return false;

            _rules = rules;
            return true;
        }
    }

    public bool TryUpdate(Func<RuleSet, RuleSet> change)
    {
        ArgumentNullException.ThrowIfNull(change);

        lock (_gate)
            return TrySet(change(Get()));
    }

    private static RuleSet? Parse(byte[] bytes)
    {
        try
        {
            // Правило без предела срабатывало бы на всём подряд
            return JsonSerializer.Deserialize(bytes, RuleJson.Default.RuleSet) is { } rules
                ? rules with
                {
                    Limits = [.. rules.Limits
                        .Where(rule => rule is { Program: not null, Bytes: > 0 } && rule.HoldFor > TimeSpan.Zero)
                        .DistinctBy(rule => rule.Program.Key)
                        .Select(rule => rule with { Reaction = Known(rule.Reaction) })],
                    CpuLimits = [.. rules.CpuLimits
                        .Where(rule => rule is { Program: not null, Percent: > 0 } && rule.HoldFor > TimeSpan.Zero)
                        .DistinctBy(rule => rule.Program.Key)
                        .Select(rule => rule with { Reaction = rule.Reaction == RuleReaction.Warn ? RuleReaction.Warn : RuleReaction.Record })],
                    EcoPrograms = [.. rules.EcoPrograms.Where(program => program is not null).DistinctBy(program => program.Key)],
                    Bans = [.. rules.Bans.Where(ban => ban is { Program: not null }).DistinctBy(ban => ban.Program.Key)],
                    OnGrowth = Known(rules.OnGrowth),
                }
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Непонятное разрешение это не разрешение.</summary>
    private static RuleReaction Known(RuleReaction reaction) => Enum.IsDefined(reaction) ? reaction : RuleReaction.Record;

    private static bool IsDiskError(Exception e) => e is IOException or UnauthorizedAccessException;

    private RuleSet? Load()
    {
        if (_rules is not null)
            return _rules;

        try
        {
            _rules = Parse(File.ReadAllBytes(_path));
            if (_rules is null)
            {
                File.Move(_path, _path + ".bad", overwrite: true);
                _rules = RuleSet.Default;
            }
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            _rules = RuleSet.Default;
        }
        catch (Exception e) when (IsDiskError(e))
        {
            return null;
        }

        return _rules;
    }

    private bool TrySave(RuleSet rules)
    {
        var temporary = _path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(rules, RuleJson.Default.RuleSet));
            File.Move(temporary, _path, overwrite: true);
            return true;
        }
        catch (Exception e) when (IsDiskError(e))
        {
            return false;
        }
    }
}
