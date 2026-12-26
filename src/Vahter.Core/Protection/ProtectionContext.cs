using Vahter.Core.Processes;

namespace Vahter.Core.Protection;

/// <summary>Что политике надо знать о компьютере и о самом Vahter. Передаётся снаружи, чтобы тесты не зависели от машины.</summary>
/// <param name="SelfPid">PID Vahter. Пока он работает, этот номер никому не достанется.</param>
/// <param name="SessionId">Сеанс, в котором работает Vahter.</param>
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
    /// <summary>Из каких программ запущен Vahter: родитель, родитель родителя и дальше.</summary>
    public IReadOnlyCollection<ProcessKey> Ancestors { get; init; } = [];

    /// <summary>
    /// Папка, куда установлен Vahter. Всё, что запущено из неё, тоже сам Vahter: служба не должна закрыть приложение,
    /// PID которого она не знает. null: защищён только <see cref="SelfPid"/>.
    /// </summary>
    public string? VahterDirectory { get; init; }

    /// <summary>
    /// Чей процесс неизвестно, значит отказ. Нужно службе: приложению Windows сама не даст тронуть системный процесс,
    /// а у службы права на это есть.
    /// </summary>
    public bool MustKnowOwner { get; init; }
}
