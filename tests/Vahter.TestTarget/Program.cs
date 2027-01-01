using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Threading;

namespace Vahter.TestTarget;

internal static class Program
{
    private const int TickMilliseconds = 50;

    private static byte[]? _memory;
    private static EventWaitHandle? _poolSignal;

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        TestTargetOptions options;
        try
        {
            options = TestTargetOptions.Parse(args);
        }
        catch (FormatException e)
        {
            Console.Error.WriteLine(e.Message);
            Console.Error.WriteLine(TestTargetOptions.Usage);
            return 2;
        }

        // Первым делом срок жизни: он сработает, даже если дальше что-то зависнет
        new Thread(() => ExitAt(options.Deadline)) { IsBackground = true }.Start();

        if (options.MemoryMB > 0)
            _memory = TakeMemory(options.MemoryMB);
        if (options.Cpu)
            new Thread(BurnCore) { IsBackground = true }.Start();
        if (options.Depth > 0 && options.After is null && !StartChildren(options))
            return 3;
        if (options.PoolWait is { } name)
            WaitInPool(name);

        Console.WriteLine($"READY pid={Environment.ProcessId}");

        if (options.After is { } signalName)
        {
            using var signal = EventWaitHandle.OpenExisting(signalName);
            signal.WaitOne();
            if (!StartChildren(options))
                return 3;
        }

        if (options.Ticks)
            PrintTicks();

        Thread.Sleep(Timeout.Infinite);
        GC.KeepAlive(_memory);
        GC.KeepAlive(_poolSignal);
        return 0;
    }

    private static void ExitAt(long deadline)
    {
        while (deadline - Environment.TickCount64 is var left and > 0)
            Thread.Sleep((int)Math.Min(left, 1000));

        Environment.Exit(0);
    }

    private static byte[] TakeMemory(int megabytes)
    {
        // Ненулевые байты: иначе Windows сожмёт или вовсе не выдаст страницы
        var memory = GC.AllocateUninitializedArray<byte>(megabytes * 1024 * 1024);
        Random.Shared.NextBytes(memory);
        return memory;
    }

    /// <summary>
    /// Ждёт событие в своём пуле потоков Windows, а не в общем пуле процесса. Общий Windows иногда будит сама, и в нём
    /// остаётся свободный поток. Заморозка застаёт его вместе со всеми, но Windows на него рассчитывает и новый не заводит.
    /// </summary>
    private static unsafe void WaitInPool(string name)
    {
        _poolSignal = EventWaitHandle.OpenExisting(name);

        var pool = PInvoke.CreateThreadpool();
        if (pool == default)
            throw new Win32Exception();

        // То же делают InitializeThreadpoolEnvironment и SetThreadpoolCallbackPool: в Windows это не функции, а код из winnt.h
        var environment = new TP_CALLBACK_ENVIRON_V3
        {
            Version = 3,
            Pool = pool,
            CallbackPriority = TP_CALLBACK_PRIORITY.TP_CALLBACK_PRIORITY_NORMAL,
            Size = (uint)sizeof(TP_CALLBACK_ENVIRON_V3),
        };
        var wait = PInvoke.CreateThreadpoolWait(&OnPoolSignal, null, &environment);
        if (wait == default)
            throw new Win32Exception();

        PInvoke.SetThreadpoolWait(wait, (HANDLE)_poolSignal.SafeWaitHandle.DangerousGetHandle(), null);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe void OnPoolSignal(PTP_CALLBACK_INSTANCE instance, void* context, PTP_WAIT wait, uint result)
    {
    }

    private static void BurnCore()
    {
        while (true)
            Thread.SpinWait(1000);
    }

    private static void PrintTicks()
    {
        for (long tick = 1; ; tick++)
        {
            Console.WriteLine($"TICK {tick}");
            Thread.Sleep(TickMilliseconds);
        }
    }

    /// <summary>Запускает детей и ждёт, пока каждый поднимет своё поддерево.</summary>
    private static bool StartChildren(TestTargetOptions options)
    {
        var children = new List<Process>();
        try
        {
            for (var i = 0; i < options.Children; i++)
            {
                // Консоль у детей общая с родителем: с CreateNoWindow у каждого завёлся бы свой conhost.exe
                var start = new ProcessStartInfo(Environment.ProcessPath!)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    StandardOutputEncoding = Encoding.UTF8,
                };
                foreach (var argument in options.ToChildArguments())
                    start.ArgumentList.Add(argument);

                var child = Process.Start(start)!;
                children.Add(child);
                Console.WriteLine(
                    $"CHILD pid={child.Id} created={child.StartTime.ToFileTimeUtc()} parent={Environment.ProcessId}");
            }

            foreach (var child in children)
            {
                if (!RelayUntilReady(child))
                {
                    Console.Error.WriteLine($"Ребёнок {child.Id} завершился, не доложив о готовности");
                    children.ForEach(c => c.Kill());
                    return false;
                }
            }

            return true;
        }
        finally
        {
            // Открытый дескриптор держал бы завершившегося ребёнка в системе
            children.ForEach(c => c.Dispose());
        }
    }

    private static bool RelayUntilReady(Process child)
    {
        while (child.StandardOutput.ReadLine() is { } line)
        {
            if (line.StartsWith("READY ", StringComparison.Ordinal))
                return true;

            Console.WriteLine(line);
        }

        return false;
    }
}
