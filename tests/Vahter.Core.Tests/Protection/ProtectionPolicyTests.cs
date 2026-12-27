using Vahter.Core.Processes;
using Vahter.Core.Protection;

namespace Vahter.Core.Tests.Protection;

public sealed class ProtectionPolicyTests
{
    private const string S32 = @"C:\Windows\System32";
    private const string Platform = @"C:\ProgramData\Microsoft\Windows Defender\Platform";
    private const string Apps = @"C:\Windows\SystemApps";
    private const string App = @"C:\Program Files\App\app.exe";
    private const int SelfPid = 9000;

    private static readonly ProtectionContext Context = new(SelfPid, 1, @"C:\Windows", @"C:\Program Files", @"C:\ProgramData");

    [Theory]
    // Опоры Windows
    [InlineData(S32 + @"\csrss.exe", ProcessAction.Kill, VerdictKind.Refused, RefusalReason.Critical)]
    [InlineData(S32 + @"\smss.exe", ProcessAction.KillTree, VerdictKind.Refused, RefusalReason.Critical)]
    [InlineData(S32 + @"\wininit.exe", ProcessAction.Suspend, VerdictKind.Refused, RefusalReason.Critical)]
    [InlineData(S32 + @"\services.exe", ProcessAction.SetPriority, VerdictKind.Refused, RefusalReason.Critical)]
    [InlineData(S32 + @"\services.exe", ProcessAction.SetSpeed, VerdictKind.Refused, RefusalReason.Critical)]
    [InlineData(S32 + @"\winlogon.exe", ProcessAction.Suspend, VerdictKind.Refused, RefusalReason.WindowsSession)]
    [InlineData(S32 + @"\dwm.exe", ProcessAction.SetPriority, VerdictKind.Refused, RefusalReason.WindowsSession)]
    [InlineData(S32 + @"\dwm.exe", ProcessAction.SetSpeed, VerdictKind.Refused, RefusalReason.WindowsSession)]
    [InlineData(S32 + @"\fontdrvhost.exe", ProcessAction.SetAffinity, VerdictKind.Refused, RefusalReason.WindowsSession)]
    [InlineData(S32 + @"\lsass.exe", ProcessAction.Kill, VerdictKind.Refused, RefusalReason.WindowsSession)]
    [InlineData(S32 + @"\LogonUI.exe", ProcessAction.Resume, VerdictKind.Refused, RefusalReason.WindowsSession)]
    [InlineData(S32 + @"\vmwp.exe", ProcessAction.Kill, VerdictKind.Refused, RefusalReason.VirtualMachine)]
    [InlineData(@"C:\Windows\servicing\TrustedInstaller.exe", ProcessAction.Kill, VerdictKind.Refused, RefusalReason.Service)]
    [InlineData(@"C:\Windows\WinSxS\amd64_stack\TiWorker.exe", ProcessAction.Kill, VerdictKind.Refused, RefusalReason.Service)]
    // svchost и запись одного и того же пути по-разному
    [InlineData(S32 + @"\svchost.exe", ProcessAction.Kill, VerdictKind.Refused, RefusalReason.ServiceHost)]
    [InlineData(@"C:\Windows\SysWOW64\svchost.exe", ProcessAction.SetAffinity, VerdictKind.Refused, RefusalReason.ServiceHost)]
    [InlineData(@"c:\WINDOWS\system32\SVCHOST.EXE", ProcessAction.Kill, VerdictKind.Refused, RefusalReason.ServiceHost)]
    [InlineData(@"\\?\C:\Windows\System32\svchost.exe", ProcessAction.Kill, VerdictKind.Refused, RefusalReason.ServiceHost)]
    [InlineData("C:/Windows/System32/svchost.exe", ProcessAction.Kill, VerdictKind.Refused, RefusalReason.ServiceHost)]
    [InlineData(@"C:\Windows\Temp\..\System32\.\svchost.exe", ProcessAction.Kill, VerdictKind.Refused, RefusalReason.ServiceHost)]
    // Defender узнаётся по папке, а не по имени
    [InlineData(Platform + @"\4.18.1\MsMpEng.exe", ProcessAction.Kill, VerdictKind.Refused, RefusalReason.Defender)]
    [InlineData(Platform + @"\9.99.9\НовоеИмя.exe", ProcessAction.Suspend, VerdictKind.Refused, RefusalReason.Defender)]
    [InlineData(@"C:\Program Files\Windows Defender\MpCmdRun.exe", ProcessAction.Kill, VerdictKind.Refused, RefusalReason.Defender)]
    [InlineData(S32 + @"\smartscreen.exe", ProcessAction.Kill, VerdictKind.Refused, RefusalReason.Defender)]
    [InlineData(S32 + @"\SecurityHealthSystray.exe", ProcessAction.Suspend, VerdictKind.Refused, RefusalReason.Defender)]
    // Системное имя в чужой папке
    [InlineData(@"D:\Games\MsMpEng.exe", ProcessAction.Kill, VerdictKind.NeedsConfirmation, RefusalReason.Impostor)]
    [InlineData(@"C:\Program Files\Windows Defender 2\MsMpEng.exe", ProcessAction.Kill, VerdictKind.NeedsConfirmation, RefusalReason.Impostor)]
    [InlineData(@"C:\Temp\explorer.exe", ProcessAction.Kill, VerdictKind.NeedsConfirmation, RefusalReason.Impostor)]
    [InlineData(@"C:\Temp\svchost.exe", ProcessAction.Kill, VerdictKind.NeedsConfirmation, RefusalReason.Impostor)]
    [InlineData(@"C:\Temp\svchost.exe", ProcessAction.Suspend, VerdictKind.NeedsConfirmation, RefusalReason.Impostor)]
    [InlineData(@"C:\Temp\svchost.exe", ProcessAction.SetPriority, VerdictKind.Allowed, RefusalReason.None)]
    [InlineData(@"C:\Temp\svchost.exe", ProcessAction.SetSpeed, VerdictKind.Allowed, RefusalReason.None)]
    [InlineData(@"C:\Windows\svchost.exe", ProcessAction.Kill, VerdictKind.NeedsConfirmation, RefusalReason.Impostor)]
    [InlineData(S32 + @"\Tasks\svchost.exe", ProcessAction.Kill, VerdictKind.NeedsConfirmation, RefusalReason.Impostor)]
    [InlineData(S32 + @"\spool\drivers\color\csrss.exe", ProcessAction.Kill, VerdictKind.NeedsConfirmation, RefusalReason.Impostor)]
    [InlineData(@"C:\Windows \System32\csrss.exe", ProcessAction.Kill, VerdictKind.NeedsConfirmation, RefusalReason.Impostor)]
    [InlineData(@"\\server\share\lsass.exe", ProcessAction.Kill, VerdictKind.NeedsConfirmation, RefusalReason.Impostor)]
    // Проводник и оболочка
    [InlineData(@"C:\Windows\explorer.exe", ProcessAction.Kill, VerdictKind.NeedsConfirmation, RefusalReason.Explorer)]
    [InlineData(@"C:\Windows\explorer.exe", ProcessAction.KillTree, VerdictKind.Refused, RefusalReason.ExplorerTree)]
    [InlineData(@"C:\Windows\explorer.exe", ProcessAction.Suspend, VerdictKind.Refused, RefusalReason.Shell)]
    [InlineData(@"C:\Windows\explorer.exe", ProcessAction.SetPriority, VerdictKind.NeedsConfirmation, RefusalReason.Explorer)]
    [InlineData(@"C:\Windows\explorer.exe", ProcessAction.SetSpeed, VerdictKind.NeedsConfirmation, RefusalReason.Explorer)]
    [InlineData(@"C:\Windows\explorer.exe", ProcessAction.SetAffinity, VerdictKind.NeedsConfirmation, RefusalReason.Explorer)]
    [InlineData(S32 + @"\sihost.exe", ProcessAction.Kill, VerdictKind.NeedsConfirmation, RefusalReason.Shell)]
    [InlineData(S32 + @"\sihost.exe", ProcessAction.KillTree, VerdictKind.Refused, RefusalReason.Shell)]
    [InlineData(S32 + @"\sihost.exe", ProcessAction.Suspend, VerdictKind.Refused, RefusalReason.Shell)]
    [InlineData(S32 + @"\sihost.exe", ProcessAction.SetPriority, VerdictKind.Allowed, RefusalReason.None)]
    [InlineData(S32 + @"\sihost.exe", ProcessAction.SetSpeed, VerdictKind.Allowed, RefusalReason.None)]
    [InlineData(@"C:\Windows\SystemApps\Shell_1\StartMenuExperienceHost.exe", ProcessAction.Kill, VerdictKind.NeedsConfirmation, RefusalReason.Shell)]
    [InlineData(S32 + @"\conhost.exe", ProcessAction.Kill, VerdictKind.NeedsConfirmation, RefusalReason.Shell)]
    [InlineData(S32 + @"\conhost.exe", ProcessAction.Suspend, VerdictKind.Refused, RefusalReason.Shell)]
    [InlineData(S32 + @"\audiodg.exe", ProcessAction.SetPriority, VerdictKind.Refused, RefusalReason.Shell)]
    [InlineData(S32 + @"\audiodg.exe", ProcessAction.SetSpeed, VerdictKind.Refused, RefusalReason.Shell)]
    // Экран блокировки, запрос пароля, ввод текста: заморозь их, и к Vahter не вернуться
    [InlineData(Apps + @"\Microsoft.LockApp_1\LockApp.exe", ProcessAction.Suspend, VerdictKind.Refused, RefusalReason.Shell)]
    [InlineData(Apps + @"\Microsoft.LockApp_1\LockApp.exe", ProcessAction.Kill, VerdictKind.NeedsConfirmation, RefusalReason.Shell)]
    [InlineData(Apps + @"\microsoft.creddialoghost_1\CredDialogHost.exe", ProcessAction.Suspend, VerdictKind.Refused, RefusalReason.Shell)]
    [InlineData(Apps + @"\Client.Core_1\LogonWebHostProduct.exe", ProcessAction.Suspend, VerdictKind.Refused, RefusalReason.Shell)]
    [InlineData(Apps + @"\Text_1\Microsoft.AsyncTextService.exe", ProcessAction.Suspend, VerdictKind.Refused, RefusalReason.Shell)]
    [InlineData(S32 + @"\LockAppHost.exe", ProcessAction.Suspend, VerdictKind.Refused, RefusalReason.Shell)]
    [InlineData(S32 + @"\LockScreenContentServer.exe", ProcessAction.Suspend, VerdictKind.Refused, RefusalReason.Shell)]
    [InlineData(S32 + @"\CredentialUIBroker.exe", ProcessAction.Suspend, VerdictKind.Refused, RefusalReason.Shell)]
    [InlineData(S32 + @"\ShellHost_UIA.exe", ProcessAction.Suspend, VerdictKind.Refused, RefusalReason.Shell)]
    [InlineData(S32 + @"\consent.exe", ProcessAction.Suspend, VerdictKind.Refused, RefusalReason.Shell)]
    [InlineData(S32 + @"\BioIso.exe", ProcessAction.Kill, VerdictKind.Refused, RefusalReason.WindowsSession)]
    [InlineData(Apps + @"\Microsoft.Windows.AppRep.ChxApp_1\CHXSmartScreen.exe", ProcessAction.Kill, VerdictKind.Refused, RefusalReason.Defender)]
    [InlineData(@"C:\Temp\LockApp.exe", ProcessAction.Kill, VerdictKind.NeedsConfirmation, RefusalReason.Impostor)]
    // Обычные программы
    [InlineData(S32 + @"\cmd.exe", ProcessAction.Kill, VerdictKind.Allowed, RefusalReason.None)]
    [InlineData(S32 + @"\WindowsPowerShell\v1.0\powershell.exe", ProcessAction.Suspend, VerdictKind.Allowed, RefusalReason.None)]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe", ProcessAction.KillTree, VerdictKind.Allowed, RefusalReason.None)]
    [InlineData(@"D:\Telegram Desktop\Telegram.exe", ProcessAction.Suspend, VerdictKind.Allowed, RefusalReason.None)]
    [InlineData(@"D:\Tools\Vahter.App.exe", ProcessAction.Kill, VerdictKind.Allowed, RefusalReason.None)]
    [InlineData(@"D:\Tools\Vahter.TestTarget.exe", ProcessAction.SetAffinity, VerdictKind.Allowed, RefusalReason.None)]
    // Путь есть, но понять его нельзя
    [InlineData(@"C:\PROGRA~1\App\app.exe", ProcessAction.Kill, VerdictKind.Refused, RefusalReason.Unknown)]
    [InlineData(@"\Device\HarddiskVolume3\App\app.exe", ProcessAction.Kill, VerdictKind.Refused, RefusalReason.Unknown)]
    public void Process_is_judged_by_name_and_exact_folder(
        string path, ProcessAction action, VerdictKind kind, RefusalReason reason) =>
        AssertVerdict(Facts(path), action, kind, reason);

    [Theory]
    [InlineData(App, true, false, 1, ProcessAction.Kill, RefusalReason.Critical)]
    [InlineData(App, false, true, 1, ProcessAction.Suspend, RefusalReason.Protected)]
    [InlineData(App, null, false, 1, ProcessAction.Kill, RefusalReason.Unknown)]
    [InlineData(App, false, null, 1, ProcessAction.SetPriority, RefusalReason.Unknown)]
    [InlineData(App, false, null, 1, ProcessAction.SetSpeed, RefusalReason.Unknown)]
    [InlineData(App, false, false, null, ProcessAction.Kill, RefusalReason.Unknown)]
    [InlineData(App, false, false, 2, ProcessAction.Kill, RefusalReason.OtherSession)]
    [InlineData(null, false, false, 1, ProcessAction.Kill, RefusalReason.Unknown)]
    [InlineData(null, true, null, null, ProcessAction.Kill, RefusalReason.Critical)]
    [InlineData(null, null, true, null, ProcessAction.Kill, RefusalReason.Protected)]
    [InlineData(S32 + @"\lsass.exe", null, null, null, ProcessAction.Kill, RefusalReason.WindowsSession)]
    [InlineData(S32 + @"\svchost.exe", null, null, 0, ProcessAction.Kill, RefusalReason.ServiceHost)]
    [InlineData(Platform + @"\4.18.1\MsMpEng.exe", null, true, 0, ProcessAction.Suspend, RefusalReason.Defender)]
    [InlineData(S32 + @"\spoolsv.exe", false, false, 0, ProcessAction.Kill, RefusalReason.Service)]
    [InlineData(S32 + @"\taskhostw.exe", false, false, 0, ProcessAction.Kill, RefusalReason.Service)]
    // Windows не дала открыть процесс, известен только путь. Точная причина важнее общей
    [InlineData(App, null, null, null, ProcessAction.Kill, RefusalReason.SystemOwned)]
    [InlineData(App, null, null, null, ProcessAction.SetPriority, RefusalReason.SystemOwned)]
    [InlineData(App, null, null, null, ProcessAction.SetSpeed, RefusalReason.SystemOwned)]
    [InlineData(S32 + @"\spoolsv.exe", null, null, null, ProcessAction.Suspend, RefusalReason.SystemOwned)]
    [InlineData(S32 + @"\dllhost.exe", null, null, null, ProcessAction.Kill, RefusalReason.SystemOwned)]
    [InlineData(S32 + @"\csrss.exe", null, null, null, ProcessAction.Kill, RefusalReason.Critical)]
    [InlineData(@"C:\Temp\svchost.exe", null, null, null, ProcessAction.Kill, RefusalReason.Impostor)]
    [InlineData(@"C:\Temp\svchost.exe", null, null, null, ProcessAction.SetPriority, RefusalReason.Impostor)]
    [InlineData(@"C:\Temp\svchost.exe", null, null, null, ProcessAction.SetSpeed, RefusalReason.Impostor)]
    [InlineData(null, null, null, null, ProcessAction.Kill, RefusalReason.Unknown)]
    [InlineData(@"C:\PROGRA~1\App\app.exe", null, null, null, ProcessAction.Kill, RefusalReason.Unknown)]
    [InlineData(@"C:\Temp\svchost.exe", true, false, 1, ProcessAction.Kill, RefusalReason.Impostor)]
    [InlineData(@"C:\Temp\svchost.exe", true, false, 1, ProcessAction.SetPriority, RefusalReason.Impostor)]
    [InlineData(@"C:\Temp\svchost.exe", true, false, 1, ProcessAction.SetSpeed, RefusalReason.Impostor)]
    public void Dangerous_or_unknown_facts_mean_refusal(
        string? path, bool? critical, bool? guarded, int? session, ProcessAction action, RefusalReason reason) =>
        AssertVerdict(
            Facts(path) with { IsCritical = critical, IsProtected = guarded, SessionId = session },
            action,
            VerdictKind.Refused,
            reason);

    [Theory]
    [InlineData(0, "System Idle Process", null, RefusalReason.Kernel)]
    [InlineData(4, "System", null, RefusalReason.Kernel)]
    [InlineData(120, "Registry", null, RefusalReason.Kernel)]
    [InlineData(2500, "MemCompression", "MemCompression", RefusalReason.Kernel)]
    [InlineData(9100, "vmmemWSL", "vmmemWSL", RefusalReason.VirtualMachine)]
    [InlineData(9101, "vmmem", null, RefusalReason.VirtualMachine)]
    [InlineData(500, "svchost.exe", null, RefusalReason.Unknown)]
    public void Process_without_a_file_is_refused(int pid, string name, string? path, RefusalReason reason)
    {
        var facts = new ProcessFacts { Key = new ProcessKey(pid, 1), ImageName = name, ImagePath = path };

        AssertVerdict(facts, ProcessAction.Kill, VerdictKind.Refused, reason);
        AssertVerdict(facts, ProcessAction.Suspend, VerdictKind.Refused, reason);
    }

    [Fact]
    public void Renamed_file_of_a_running_system_process_stays_protected() =>
        AssertVerdict(
            Facts(@"C:\Windows\WinSxS\Temp\PendingDeletes\$$DeleteMe.svchost.exe.01") with { ImageName = "svchost.exe" },
            ProcessAction.Kill,
            VerdictKind.Refused,
            RefusalReason.ServiceHost);

    [Theory]
    [InlineData("")]
    [InlineData("RUNTIM~1.EXE")]
    public void Unknown_launch_name_means_refusal(string imageName) =>
        AssertVerdict(Facts(App) with { ImageName = imageName }, ProcessAction.Kill, VerdictKind.Refused, RefusalReason.Unknown);

    [Theory]
    [InlineData(ProcessAction.Kill, VerdictKind.NeedsConfirmation, RefusalReason.Ancestor)]
    [InlineData(ProcessAction.KillTree, VerdictKind.NeedsConfirmation, RefusalReason.Ancestor)]
    [InlineData(ProcessAction.Suspend, VerdictKind.NeedsConfirmation, RefusalReason.Ancestor)]
    [InlineData(ProcessAction.Resume, VerdictKind.Allowed, RefusalReason.None)]
    [InlineData(ProcessAction.SetPriority, VerdictKind.Allowed, RefusalReason.None)]
    [InlineData(ProcessAction.SetSpeed, VerdictKind.Allowed, RefusalReason.None)]
    [InlineData(ProcessAction.SetAffinity, VerdictKind.Allowed, RefusalReason.None)]
    public void Program_that_started_vahter_needs_confirmation(ProcessAction action, VerdictKind kind, RefusalReason reason)
    {
        var facts = Facts(S32 + @"\cmd.exe");

        AssertVerdict(facts, action, kind, reason, Context with { Ancestors = [facts.Key] });
        AssertVerdict(
            facts, action, VerdictKind.Allowed, RefusalReason.None, Context with { Ancestors = [facts.Key with { CreateTime = 2 }] });
    }

    [Theory]
    [InlineData(@"C:\Windows\explorer.exe", ProcessAction.KillTree, VerdictKind.Refused, RefusalReason.ExplorerTree)]
    [InlineData(S32 + @"\conhost.exe", ProcessAction.Suspend, VerdictKind.Refused, RefusalReason.Shell)]
    [InlineData(S32 + @"\svchost.exe", ProcessAction.Kill, VerdictKind.Refused, RefusalReason.ServiceHost)]
    [InlineData(@"C:\Temp\svchost.exe", ProcessAction.Kill, VerdictKind.NeedsConfirmation, RefusalReason.Impostor)]
    public void Being_an_ancestor_does_not_soften_other_rules(
        string path, ProcessAction action, VerdictKind kind, RefusalReason reason)
    {
        var facts = Facts(path);
        AssertVerdict(facts, action, kind, reason, Context with { Ancestors = [facts.Key] });
    }

    [Fact]
    public void Vahter_refuses_every_action_on_itself()
    {
        var self = Facts(App) with { Key = new ProcessKey(SelfPid, 1) };

        foreach (var action in Enum.GetValues<ProcessAction>())
            AssertVerdict(self, action, VerdictKind.Refused, RefusalReason.Self);
    }

    [Theory]
    [InlineData(@"C:\Program Files\Vahter\Vahter.App.exe", VerdictKind.Refused, RefusalReason.Self)]
    [InlineData(@"c:\program files\VAHTER\tools\new name.exe", VerdictKind.Refused, RefusalReason.Self)]
    [InlineData(@"C:\Program Files\Vahter 2\Vahter.App.exe", VerdictKind.Allowed, RefusalReason.None)]
    [InlineData(App, VerdictKind.Allowed, RefusalReason.None)]
    public void Everything_in_the_folder_of_vahter_is_vahter(string path, VerdictKind kind, RefusalReason reason)
    {
        var context = Context with { VahterDirectory = @"C:\Program Files\Vahter" };

        foreach (var action in Enum.GetValues<ProcessAction>())
            AssertVerdict(Facts(path), action, kind, reason, context);
    }

    [Fact]
    public void Missing_or_replaced_process_is_unknown()
    {
        var key = new ProcessKey(500, 1);
        var replaced = Facts(App) with { Key = new ProcessKey(500, 2) };
        var refused = ProtectionVerdict.Refuse(RefusalReason.Unknown);

        Assert.Equal(refused, new ProtectionPolicy(new OneProcess(null), Context).Check(key, ProcessAction.Kill));
        Assert.Equal(refused, new ProtectionPolicy(new OneProcess(replaced), Context).Check(key, ProcessAction.Kill));
    }

    [Fact]
    public void Every_reason_has_its_own_text_for_people()
    {
        Assert.Empty(RefusalText.For(RefusalReason.None));

        var texts = Enum.GetValues<RefusalReason>().Where(x => x != RefusalReason.None).Select(RefusalText.For).ToList();
        Assert.All(texts, x => Assert.False(string.IsNullOrWhiteSpace(x)));
        Assert.Equal(texts.Count, texts.Distinct().Count());
    }

    [Theory]
    [InlineData(ProcessAction.Kill)]
    [InlineData(ProcessAction.KillTree)]
    [InlineData(ProcessAction.Suspend)]
    [InlineData(ProcessAction.Resume)]
    [InlineData(ProcessAction.SetPriority)]
    [InlineData(ProcessAction.SetSpeed)]
    [InlineData(ProcessAction.SetAffinity)]
    public void Process_of_windows_itself_is_never_touched(ProcessAction action)
    {
        // Обычная программа, но от имени SYSTEM и в сеансе человека. У приложения на неё нет прав, а у службы есть
        var system = Facts(App) with { IsOwnedByUser = false };
        AssertVerdict(system, action, VerdictKind.Refused, RefusalReason.SystemOwned);
        AssertVerdict(system, action, VerdictKind.Refused, RefusalReason.SystemOwned, Context with { MustKnowOwner = true });
    }

    [Fact]
    public void Service_does_not_touch_a_process_whose_owner_is_unknown()
    {
        var service = Context with { MustKnowOwner = true };
        AssertVerdict(Facts(App), ProcessAction.Kill, VerdictKind.Refused, RefusalReason.Unknown, service);
        AssertVerdict(Facts(App) with { IsOwnedByUser = true }, ProcessAction.Kill, VerdictKind.Allowed, RefusalReason.None, service);

        // Приложение не видит хозяина программ, запущенных от администратора, и дальше его остановит сама Windows
        AssertVerdict(Facts(App), ProcessAction.Kill, VerdictKind.Allowed, RefusalReason.None);
    }

    private static ProcessFacts Facts(string? path) => new()
    {
        Key = new ProcessKey(500, 1),
        ImageName = path is null ? "app.exe" : Path.GetFileName(path),
        ImagePath = path,
        IsCritical = false,
        IsProtected = false,
        SessionId = 1,
    };

    private static void AssertVerdict(
        ProcessFacts facts, ProcessAction action, VerdictKind kind, RefusalReason reason, ProtectionContext? context = null) =>
        Assert.Equal(
            new ProtectionVerdict(kind, reason),
            new ProtectionPolicy(new OneProcess(facts), context ?? Context).Check(facts.Key, action));

    private sealed class OneProcess(ProcessFacts? facts) : IProcessInspector
    {
        public ProcessFacts? Inspect(ProcessKey key) => facts;
    }
}
