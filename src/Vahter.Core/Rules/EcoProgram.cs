namespace Vahter.Core.Rules;

/// <summary>Программа, которой человек включил экономичный режим.</summary>
/// <param name="Key">По нему она узнаётся в кадре. Не разбирать и не показывать.</param>
/// <param name="Name">Имя файла.</param>
/// <param name="IsOneRun">
/// node, java, cmd: по имени не понять, что внутри, поэтому режим относится к одному запуску и кончается вместе с ним.
/// </param>
/// <param name="Path">Где лежит. Бывает неизвестен, и тогда в файле его нет: без значения по умолчанию файл не прочитался бы.</param>
public sealed record EcoProgram(string Key, string Name, bool IsOneRun, string? Path = null);
