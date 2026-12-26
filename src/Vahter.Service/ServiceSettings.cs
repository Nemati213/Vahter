using System.Security.Principal;

namespace Vahter.Service;

/// <summary>
/// Настройки из командной строки службы. Менять её может только администратор, поэтому отдельное защищённое место
/// для них не нужно.
/// </summary>
/// <param name="UserSid">Кому служба отвечает.</param>
/// <param name="DataFolder">Где лежат история, журнал и список замороженных.</param>
/// <param name="ActionsEnabled">Можно ли через службу закрывать и замораживать процессы.</param>
internal sealed record ServiceSettings(string UserSid, string DataFolder, bool ActionsEnabled)
{
    public const string UserOption = "--user";
    public const string DataOption = "--data";
    public const string ActionsOption = "--allow-actions";

    /// <exception cref="ArgumentException">Чего-то не хватает или есть лишнее. Угадывать нельзя: от этого зависит, кого пускать.</exception>
    public static ServiceSettings Parse(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string? user = null;
        string? data = null;
        var actions = false;
        for (var i = 0; i < arguments.Count; i++)
        {
            switch (arguments[i])
            {
                case UserOption when user is null && i + 1 < arguments.Count:
                    user = ParseUser(arguments[++i]);
                    break;

                case DataOption when data is null && i + 1 < arguments.Count && Path.IsPathFullyQualified(arguments[i + 1]):
                    data = Path.GetFullPath(arguments[++i]);
                    break;

                case ActionsOption:
                    actions = true;
                    break;

                default:
                    throw new ArgumentException($"Непонятный параметр «{arguments[i]}»", nameof(arguments));
            }
        }

        return new ServiceSettings(
            user ?? throw new ArgumentException($"Не указан пользователь: {UserOption} <SID>", nameof(arguments)),
            data ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Vahter"),
            actions);
    }

    private static string ParseUser(string text)
    {
        var sid = new SecurityIdentifier(text);

        // Группа вроде «Все» открыла бы канал всем подряд. S-1-12-1 это рабочие учётные записи Microsoft
        return sid.IsAccountSid() || sid.Value.StartsWith("S-1-12-1-", StringComparison.Ordinal)
            ? sid.Value
            : throw new ArgumentException($"«{text}» не учётная запись пользователя", nameof(text));
    }
}
