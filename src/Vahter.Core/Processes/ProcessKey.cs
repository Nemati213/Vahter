namespace Vahter.Core.Processes;

/// <summary>
/// Личность процесса. Одного PID мало: Windows отдаёт освободившийся номер другому процессу.
/// </summary>
/// <param name="Pid">Номер процесса.</param>
/// <param name="CreateTime">Время создания, FILETIME в UTC (шаг 100 нс), как его отдаёт ядро.</param>
public readonly record struct ProcessKey(int Pid, long CreateTime)
{
    public DateTime StartedAtUtc => DateTime.FromFileTimeUtc(CreateTime);

    public override string ToString() => $"{Pid}@{CreateTime}";
}
