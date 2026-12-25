using System.Diagnostics;
using System.IO;
using Microsoft.Extensions.DependencyInjection;
using Vahter.Core.Actions;
using Vahter.Core.Journal;
using Vahter.Core.Memory;
using Vahter.Core.Monitoring;
using Vahter.Core.Processes;
using Vahter.Core.Programs;
using Vahter.Core.Protection;
using Vahter.Core.Suspension;
using Vahter.Core.Tree;
using Vahter.Native;

namespace Vahter.App;

/// <summary>Подключает настоящие процессы: Core и Native.</summary>
internal static class PlatformServices
{
    public static void Register(IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IProcessInspector>(_ => new ProcessInspector());
        services.AddSingleton<IProcessAccess>(_ => new ProcessAccess());
        services.AddSingleton<IProcessDescriber>(_ => new ProcessDescriber());
        services.AddSingleton<IMemoryStatusSource>(_ => new SystemMemoryStatusSource());
        services.AddSingleton<IProgramAggregator>(provider =>
        {
            var describer = provider.GetRequiredService<IProcessDescriber>();
            return new ProgramAggregator(key => describer.Describe(key).ImagePath);
        });
        services.AddSingleton<IMemoryPressureEvaluator>(_ => new MemoryPressureEvaluator());
        services.AddSingleton<IProcessTreeBuilder>(provider => new ProcessTreeBuilder(
            provider.GetRequiredService<TimeProvider>(), ProcessorInfo.LogicalProcessorCount));

        services.AddSingleton<IProtectionPolicy>(provider => new ProtectionPolicy(
            provider.GetRequiredService<IProcessInspector>(), CreateProtectionContext()));
        services.AddSingleton<IActionJournal>(provider => new JsonLinesActionJournal(
            GetDataFile("journal.jsonl"), provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ISuspendedProcessStore>(_ => new JsonSuspendedProcessStore(GetDataFile("suspended.json")));

        // Источник снимков не потокобезопасен, поэтому у монитора и у контроллера он свой
        services.AddSingleton<IProcessMonitor>(provider => new ProcessMonitor(
            new NtProcessSnapshotSource(provider.GetRequiredService<TimeProvider>()),
            provider.GetRequiredService<IMemoryStatusSource>(),
            provider.GetRequiredService<IProcessTreeBuilder>(),
            provider.GetRequiredService<IProgramAggregator>(),
            provider.GetRequiredService<IMemoryPressureEvaluator>(),
            provider.GetRequiredService<IProcessDescriber>(),
            provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IProcessController>(provider => new ProcessController(
            provider.GetRequiredService<IProtectionPolicy>(),
            provider.GetRequiredService<IProcessAccess>(),
            new NtProcessSnapshotSource(provider.GetRequiredService<TimeProvider>()),
            provider.GetRequiredService<IProcessInspector>(),
            provider.GetRequiredService<IActionJournal>(),
            provider.GetRequiredService<ISuspendedProcessStore>(),
            provider.GetRequiredService<TimeProvider>()));

        services.AddSingleton<Func<RefusalReason, string>>(_ => RefusalText.For);
    }

    private static ProtectionContext CreateProtectionContext()
    {
        using var self = Process.GetCurrentProcess();
        return new ProtectionContext(
            self.Id,
            self.SessionId,
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
    }

    private static string GetDataFile(string name)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vahter");
        Directory.CreateDirectory(folder);
        return Path.Combine(folder, name);
    }
}
