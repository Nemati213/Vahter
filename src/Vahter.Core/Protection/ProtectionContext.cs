using Vahter.Core.Processes;

namespace Vahter.Core.Protection;

/// <summary>Что политике надо знать о компьютере и о самом «Вахтере». Передаётся снаружи, чтобы тесты не зависели от машины.</summary>
/// <param name="SelfPid">PID «Вахтера». Пока он работает, этот номер никому не достанется.</param>
/// <param name="SessionId">Сеанс, в котором работает «Вахтер».</param>
/// <param name="WindowsDirectory">Папка Windows. Брать из системы, а не из переменной среды: её можно подменить.</param>
/// <param name="ProgramFilesDirectory">Папка Program Files.</param>
/// <param name="ProgramDataDirectory">Папка ProgramData.</param>
public sealed record ProtectionContext(
    int SelfPid,
    int SessionId,
    string WindowsDirectory,
    string ProgramFilesDirectory,
    string ProgramDataDirectory)
{
    /// <summary>Из каких программ запущен «Вахтер»: родитель, родитель родителя и дальше.</summary>
    public IReadOnlyCollection<ProcessKey> Ancestors { get; init; } = [];
}
