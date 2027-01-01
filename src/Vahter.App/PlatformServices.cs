using System.IO;
using Microsoft.Extensions.DependencyInjection;
using Vahter.App.Focus;
using Vahter.App.Lists;
using Vahter.App.Resources;
using Vahter.App.Shell;
using Vahter.Core.Actions;
using Vahter.Core.Desktop;
using Vahter.Core.Ipc;
using Vahter.Core.Journal;
using Vahter.Core.Memory;
using Vahter.Core.Monitoring;
using Vahter.Core.Processes;
using Vahter.Core.Programs;
using Vahter.Core.Protection;
using Vahter.Core.Rules;
using Vahter.Core.Startup;
using Vahter.Core.Suspension;
using Vahter.Core.Tree;
using Vahter.Core.Usage;
using Vahter.Native;
using Vahter.Native.Desktop;
using Vahter.Native.Focus;
using Vahter.Native.Pipes;
using Vahter.Native.Startup;

namespace Vahter.App;

/// <summary>Подключает настоящие процессы: Core и Native.</summary>
internal static class PlatformServices
{
    public static void Register(IServiceCollection services) => Register(services, Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vahter"));

    /// <param name="dataFolder">Где лежат журнал, списки замороженных и приторможенных, правила и настройки.</param>
    public static void Register(IServiceCollection services, string dataFolder)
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
            provider.GetRequiredService<IProcessInspector>(), ProtectionContexts.Create()));
        services.AddSingleton<IActionJournal>(provider => new JsonLinesActionJournal(
            GetDataFile(dataFolder, "journal.jsonl"), provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ISuspendedProcessStore>(_ => new JsonSuspendedProcessStore(GetDataFile(dataFolder, "suspended.json")));

        services.AddSingleton<IRuleStore>(_ => new JsonRuleStore(GetDataFile(dataFolder, "rules.json")));
        services.AddSingleton<IRuleLog>(_ => new JsonLinesRuleLog(GetDataFile(dataFolder, "rules-log.jsonl")));

        services.AddSingleton<IScreenAttention>(_ => new ScreenAttention());
        services.AddSingleton(provider => new CloseForecaster(CreateRulePolicy(provider), provider.GetRequiredService<IScreenAttention>()));

        services.AddSingleton<ISoundActivity>(_ => new SoundActivity());
        services.AddSingleton<ISlowedStore>(_ => new JsonSlowedStore(GetDataFile(dataFolder, "slowed.json")));
        services.AddSingleton(provider => new SlowForecaster(
            CreateRulePolicy(provider),
            CreatePriorityReader(provider),
            provider.GetRequiredService<IScreenAttention>(),
            provider.GetRequiredService<ISoundActivity>()));
        services.AddSingleton(provider => new SlowKeeper(
            CreateRuleController(provider),
            CreatePriorityReader(provider),
            new NtProcessSnapshotSource(provider.GetRequiredService<TimeProvider>()),
            provider.GetRequiredService<ISlowedStore>(),
            Strings.RuleBackground,
            provider.GetRequiredService<TimeProvider>()));

        // Свой контроллер: политика строже, а службы за ним нет
        services.AddSingleton(provider => new RuleCloser(
            CreateRuleController(provider),
            provider.GetRequiredService<CloseForecaster>(),
            provider.GetRequiredService<IRuleLog>(),
            RuleTexts.NameOf,
            provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton(provider => new LaunchGuard(
            provider.GetRequiredService<IProcessMonitor>(),
            provider.GetRequiredService<IProcessDescriber>(),
            provider.GetRequiredService<IRuleStore>(),
            provider.GetRequiredService<IRuleLog>(),
            CreateRuleController(provider),
            CreateRulePolicy(provider),
            ProtectionContexts.Create(),
            RuleTexts.NameOf,
            provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton(provider =>
        {
            var access = provider.GetRequiredService<IProcessAccess>();
            return new EcoKeeper(
                provider.GetRequiredService<IProcessMonitor>(),
                provider.GetRequiredService<IProcessDescriber>(),
                provider.GetRequiredService<IRuleStore>(),
                CreateRuleController(provider),
                ModeOf,
                RuleTexts.NameOf);

            SpeedMode? ModeOf(ProcessKey key)
            {
                using var process = access.OpenVerified(key, ProcessRights.None);
                return process?.GetSpeed();
            }
        });

        // Источник снимков не потокобезопасен, поэтому у монитора и у контроллера он свой
        services.AddSingleton<IProcessMonitor>(provider => new ProcessMonitor(
            new NtProcessSnapshotSource(provider.GetRequiredService<TimeProvider>()),
            provider.GetRequiredService<IMemoryStatusSource>(),
            provider.GetRequiredService<IProcessTreeBuilder>(),
            provider.GetRequiredService<IProgramAggregator>(),
            provider.GetRequiredService<IMemoryPressureEvaluator>(),
            provider.GetRequiredService<IProcessDescriber>(),
            provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IProcessController>(provider =>
        {
            var time = provider.GetRequiredService<TimeProvider>();
            var inspector = provider.GetRequiredService<IProcessInspector>();
            var suspended = provider.GetRequiredService<ISuspendedProcessStore>();
            var own = new ProcessController(
                provider.GetRequiredService<IProtectionPolicy>(),
                provider.GetRequiredService<IProcessAccess>(),
                new NtProcessSnapshotSource(time),
                inspector,
                provider.GetRequiredService<IActionJournal>(),
                suspended,
                time);
            return new ServiceAssistedController(own, provider.GetRequiredService<IServiceClient>(), suspended, inspector, time);
        });

        services.AddSingleton<IServiceClient>(provider => new PipeClient(provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IFocusSource>(_ => new FocusWatcher());
        services.AddSingleton(provider => new FocusReporter(
            provider.GetRequiredService<IFocusSource>(),
            provider.GetRequiredService<IServiceClient>(),
            provider.GetRequiredService<TimeProvider>()));

        services.AddSingleton<ITrayIcon>(_ => new TrayIcon());
        services.AddSingleton<IStartupSource>(_ => new StartupSource());
        services.AddSingleton<IAutostart>(_ => new RunKeyAutostart(Environment.ProcessPath!));
        services.AddSingleton<IAppSettings>(_ => new JsonAppSettings(GetDataFile(dataFolder, "settings.json")));

        services.AddSingleton<Func<RefusalReason, string>>(_ => RefusalText.For);
    }

    /// <summary>Политика для правил, строже обычной: не узнали хозяина процесса, значит правило его не трогает.</summary>
    private static ProtectionPolicy CreateRulePolicy(IServiceProvider provider) => new(
        provider.GetRequiredService<IProcessInspector>(), ProtectionContexts.Create() with { MustKnowOwner = true });

    private static Func<ProcessKey, ProcessPriority?> CreatePriorityReader(IServiceProvider provider)
    {
        var access = provider.GetRequiredService<IProcessAccess>();
        return key =>
        {
            using var process = access.OpenVerified(key, ProcessRights.None);
            return process?.GetPriority();
        };
    }

    private static ProcessController CreateRuleController(IServiceProvider provider)
    {
        var time = provider.GetRequiredService<TimeProvider>();
        return new ProcessController(
            CreateRulePolicy(provider),
            provider.GetRequiredService<IProcessAccess>(),
            new NtProcessSnapshotSource(time),
            provider.GetRequiredService<IProcessInspector>(),
            provider.GetRequiredService<IActionJournal>(),
            provider.GetRequiredService<ISuspendedProcessStore>(),
            time);
    }

    private static string GetDataFile(string folder, string name)
    {
        Directory.CreateDirectory(folder);
        return Path.Combine(folder, name);
    }
}
