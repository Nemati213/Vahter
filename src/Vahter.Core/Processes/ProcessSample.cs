namespace Vahter.Core.Processes;

/// <summary>Сырые показания одного процесса из одного снимка. Счётчики накопительные.</summary>
public sealed record ProcessSample
{
    public required ProcessKey Key { get; init; }

    /// <summary>PID родителя, как его записала Windows. Сам по себе ничего не доказывает.</summary>
    public required int ParentPid { get; init; }

    public required string ImageName { get; init; }

    public int SessionId { get; init; }

    /// <summary>Время процессора в ядре, единицы по 100 нс.</summary>
    public long KernelTime { get; init; }

    /// <summary>Время процессора в пользовательском режиме, единицы по 100 нс.</summary>
    public long UserTime { get; init; }

    /// <summary>Выделенная память (private bytes).</summary>
    public long PrivateBytes { get; init; }

    /// <summary>Память, которая сейчас в оперативке (working set).</summary>
    public long WorkingSetBytes { get; init; }

    /// <summary>Прочитано байт всеми видами ввода-вывода, включая сеть и каналы.</summary>
    public long ReadBytes { get; init; }

    /// <summary>Записано байт всеми видами ввода-вывода, включая сеть и каналы.</summary>
    public long WriteBytes { get; init; }

    public int ThreadCount { get; init; }

    public int HandleCount { get; init; }

    /// <summary>Сколько потоков стоит на приостановке. У работающих программ бывает больше нуля.</summary>
    public int SuspendedThreadCount { get; init; }

    /// <summary>Все потоки процесса стоят на приостановке.</summary>
    public bool IsSuspended { get; init; }
}
