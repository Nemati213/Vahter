using System.Globalization;

namespace Vahter.TestTarget;

internal sealed record TestTargetOptions
{
    // Подопытные не должны съесть машину из-за опечатки в тесте
    private const int MaxProcesses = 64;
    private const int MaxTotalMemoryMB = 1024;
    private const int MaxLifetimeSeconds = 600;

    public const string Usage = """
        Vahter.TestTarget: подопытный процесс для тестов.

          --children N    сколько детей запустить (по умолчанию 0)
          --depth D       сколько поколений детей (по умолчанию 1, если есть --children)
          --memory MB     выделить и заполнить память, в каждом процессе дерева
          --cpu           грузить одно ядро, в каждом процессе дерева
          --ticks         печатать TICK <n> раз в 50 мс, только в самом первом процессе
          --after E       запустить детей не сразу, а когда подадут событие с именем E. READY тогда печатается до них
          --pool-wait E   ждать событие с именем E в пуле потоков Windows, только в самом первом процессе
          --lifetime S    завершиться через S секунд (по умолчанию 120, не больше 600)

        Печатает CHILD pid=<pid> created=<FILETIME UTC> parent=<pid> на каждого потомка,
        затем READY pid=<pid>, когда всё дерево готово.
        """;

    public int Children { get; private init; }

    public int Depth { get; private init; }

    public int MemoryMB { get; private init; }

    public bool Cpu { get; private init; }

    public bool Ticks { get; private init; }

    /// <summary>
    /// Имя события, null: не ждать. Если подать его замороженному процессу, Windows заведёт в нём новый поток,
    /// и этот поток будет работать.
    /// </summary>
    public string? PoolWait { get; private init; }

    /// <summary>Имя события, после которого запускать детей. null: сразу.</summary>
    public string? After { get; private init; }

    /// <summary>Момент завершения по <see cref="Environment.TickCount64"/>: эти часы общие для всех процессов.</summary>
    public long Deadline { get; private init; }

    public static TestTargetOptions Parse(string[] args)
    {
        int children = 0, memory = 0, lifetime = 120;
        int? depth = null;
        long? deadline = null;
        bool cpu = false, ticks = false;
        string? poolWait = null, after = null;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--children": children = (int)ReadNumber(args, ref i, MaxProcesses); break;
                case "--depth": depth = (int)ReadNumber(args, ref i, MaxProcesses); break;
                case "--memory": memory = (int)ReadNumber(args, ref i, MaxTotalMemoryMB); break;
                case "--lifetime": lifetime = (int)ReadNumber(args, ref i, MaxLifetimeSeconds); break;
                case "--cpu": cpu = true; break;
                case "--ticks": ticks = true; break;
                case "--after": after = ReadText(args, ref i); break;
                case "--pool-wait": poolWait = ReadText(args, ref i); break;

                // Служебный: ребёнок получает срок родителя, а не отсчитывает свой заново
                case "--deadline": deadline = ReadNumber(args, ref i, long.MaxValue); break;

                default: throw new FormatException($"Неизвестный аргумент: {args[i]}");
            }
        }

        var options = new TestTargetOptions
        {
            Children = children,
            Depth = children == 0 ? 0 : depth ?? 1,
            MemoryMB = memory,
            Cpu = cpu,
            Ticks = ticks,
            PoolWait = poolWait,
            After = after,
            Deadline = Math.Min(deadline ?? long.MaxValue, Environment.TickCount64 + (lifetime * 1000L)),
        };

        var processes = options.CountProcesses();
        if (processes > MaxProcesses)
            throw new FormatException($"В дереве больше {MaxProcesses} процессов");
        if (processes * memory > MaxTotalMemoryMB)
            throw new FormatException($"Дерево займёт больше {MaxTotalMemoryMB} МБ");

        return options;
    }

    public IEnumerable<string> ToChildArguments()
    {
        yield return "--children";
        yield return Children.ToString(CultureInfo.InvariantCulture);
        yield return "--depth";
        yield return (Depth - 1).ToString(CultureInfo.InvariantCulture);
        yield return "--memory";
        yield return MemoryMB.ToString(CultureInfo.InvariantCulture);
        yield return "--lifetime";
        yield return MaxLifetimeSeconds.ToString(CultureInfo.InvariantCulture);
        yield return "--deadline";
        yield return Deadline.ToString(CultureInfo.InvariantCulture);
        if (Cpu)
            yield return "--cpu";
    }

    private int CountProcesses()
    {
        int total = 1, generation = 1;
        for (var level = 0; level < Depth && total <= MaxProcesses; level++)
        {
            generation *= Children;
            total += generation;
        }

        return total;
    }

    private static string ReadText(string[] args, ref int index)
    {
        var name = args[index];
        return ++index < args.Length ? args[index] : throw new FormatException($"{name}: нужно значение");
    }

    private static long ReadNumber(string[] args, ref int index, long max)
    {
        var name = args[index];
        if (++index < args.Length
            && long.TryParse(args[index], NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            && value <= max)
        {
            return value;
        }

        throw new FormatException($"{name}: нужно целое число от 0 до {max}");
    }
}
