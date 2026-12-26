using System.Runtime.InteropServices;
using System.Security.Principal;
using Vahter.Core.Actions;
using Vahter.Core.Processes;
using Vahter.Core.Protection;

namespace Vahter.Native.Tests;

public sealed class ProcessInspectorTests
{
    private readonly ProcessInspector _inspector = new();

    [Fact]
    public void Own_process_is_fully_known()
    {
        var facts = _inspector.Inspect(CurrentProcessKey.Get());

        Assert.NotNull(facts);
        Assert.Equal(CurrentProcessKey.Get(), facts.Key);
        Assert.Equal(Environment.ProcessPath, facts.ImagePath, ignoreCase: true);
        Assert.Equal(Path.GetFileName(Environment.ProcessPath), facts.ImageName, ignoreCase: true);
        Assert.False(facts.IsCritical);
        Assert.False(facts.IsProtected);
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        Assert.Equal(self.SessionId, facts.SessionId);
    }

    [Fact]
    public void System_process_is_named_without_exceptions()
    {
        var facts = _inspector.Inspect(FindKey(p => p.Key.Pid == 4));

        Assert.NotNull(facts);
        Assert.Equal("System", facts.ImageName);
        Assert.Null(facts.ImagePath);
    }

    [Fact]
    public void Path_of_a_service_process_is_known_without_rights()
    {
        var facts = _inspector.Inspect(FindKey(p => p.ImageName == "services.exe"));

        Assert.NotNull(facts);
        Assert.Equal("services.exe", facts.ImageName);
        Assert.Equal(Path.Combine(Environment.SystemDirectory, "services.exe"), facts.ImagePath, ignoreCase: true);
    }

    [Fact]
    public void Missing_exited_and_replaced_processes_are_null()
    {
        using var target = TestTargetProcess.Start();
        Assert.NotNull(_inspector.Inspect(target.Key));
        Assert.Null(_inspector.Inspect(target.Key with { CreateTime = target.CreateTime - 1 }));
        Assert.Null(_inspector.Inspect(new ProcessKey(0, 0)));
        Assert.Null(_inspector.Inspect(new ProcessKey(-1, 0)));

        using (var process = new ProcessAccess().OpenVerified(target.Key, ProcessRights.Terminate))
            process?.Terminate();
        Assert.True(target.WaitForExit(TimeSpan.FromSeconds(30)));

        Assert.Null(_inspector.Inspect(target.Key));
    }

    [Fact]
    public void Native_path_without_drive_letter_is_unknown()
    {
        Assert.Null(ImagePaths.ToDosPath(null));
        Assert.Null(ImagePaths.ToDosPath("Registry"));
        Assert.Null(ImagePaths.ToDosPath(@"\Device\NoSuchVolume\a.exe"));
        Assert.Equal(@"\\server\share\a.exe", ImagePaths.ToDosPath(@"\Device\Mup\server\share\a.exe"));
    }

    [Theory]
    [InlineData("Windows", "explorer.exe", RefusalReason.Explorer)]
    [InlineData(@"Windows\System32", "svchost.exe", RefusalReason.ServiceHost)]
    [InlineData(@"Windows\System32", "sihost.exe", RefusalReason.Shell)]
    [InlineData(@"Windows\SystemApps\Microsoft.LockApp_1", "LockApp.exe", RefusalReason.Shell)]
    public void File_renamed_by_an_update_does_not_remove_protection(string directory, string name, RefusalReason reason)
    {
        using var folder = new TargetFolder();
        var exe = folder.AddTarget(directory, name);
        using var target = TestTargetProcess.StartFile(exe);
        var policy = new ProtectionPolicy(_inspector, ProtectionContexts.Create() with { WindowsDirectory = folder.WindowsDirectory });
        var before = Enum.GetValues<ProcessAction>().Select(x => policy.Check(target.Key, x)).ToList();
        Assert.Equal(reason, before[(int)ProcessAction.Kill].Reason);

        folder.MoveLikeWindowsUpdate(exe);

        var facts = _inspector.Inspect(target.Key);
        Assert.Contains("PendingDeletes", facts?.ImagePath, StringComparison.Ordinal);
        Assert.Equal(name, facts?.ImageName);
        Assert.Equal(before, Enum.GetValues<ProcessAction>().Select(x => policy.Check(target.Key, x)));
    }

    [Fact]
    public void Short_path_is_expanded()
    {
        using var folder = new TargetFolder();
        var exe = folder.AddTarget("Long folder name", "Vahter.TestTarget.exe");
        var shortExe = GetShortPath(exe);
        Assert.SkipUnless(shortExe.Contains('~'), "На этом диске коротких имён нет");
        using var target = TestTargetProcess.StartFile(shortExe);

        var facts = _inspector.Inspect(target.Key);

        Assert.Equal(exe, facts?.ImagePath, ignoreCase: true);
        Assert.Equal("Vahter.TestTarget.exe", facts?.ImageName, ignoreCase: true);
        Assert.True(new ProtectionPolicy(_inspector, ProtectionContexts.Create()).Check(target.Key, ProcessAction.Kill).Allowed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(@"C:\NoSuchFolder\NOSUCH~1.EXE")]
    [InlineData(@"\\localhost\C$\PROGRA~1")]
    [InlineData(@"\Device\NoSuchVolume\PROGRA~1\a.exe")]
    public void Path_that_cannot_be_expanded_stays_as_it_is(string? path) => Assert.Equal(path, ImagePaths.ToLongPath(path));

    [Fact]
    public void Every_closed_door_with_a_known_path_has_an_honest_reason()
    {
        using var source = new NtProcessSnapshotSource(TimeProvider.System);
        var policy = new ProtectionPolicy(_inspector, ProtectionContexts.Create());

        // Чужие процессы здесь только читаются
        var closed = source.Capture().Processes
            .Select(p => _inspector.Inspect(p.Key))
            .OfType<ProcessFacts>()
            .Where(facts => facts is { IsCritical: null, ImagePath: not null });

        Assert.All(closed, facts =>
        {
            foreach (var action in Enum.GetValues<ProcessAction>())
            {
                var verdict = policy.Decide(facts, action);
                Assert.Equal(VerdictKind.Refused, verdict.Kind);
                Assert.NotEqual(RefusalReason.Unknown, verdict.Reason);
            }
        });
    }

    private static string GetShortPath(string path)
    {
        var buffer = new char[1024];
        return new string(buffer, 0, (int)GetShortPathName(path, buffer, (uint)buffer.Length));
    }

    [DllImport("kernel32.dll", EntryPoint = "GetShortPathNameW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetShortPathName(string longPath, [Out] char[] shortPath, uint length);

    private static ProcessKey FindKey(Predicate<ProcessSample> match)
    {
        using var source = new NtProcessSnapshotSource(TimeProvider.System);
        return source.Capture().Processes.First(p => match(p)).Key;
    }

    [Fact]
    public void Owner_of_own_process_is_a_person()
    {
        Assert.True(_inspector.Inspect(CurrentProcessKey.Get())?.IsOwnedByUser);
    }

    [Theory]
    [InlineData("S-1-5-21-1-2-3-1001", true)]
    [InlineData("S-1-5-21-1-2-3-500", true)]
    [InlineData("S-1-12-1-1-2-3-4", true)]
    [InlineData("S-1-5-18", false)]
    [InlineData("S-1-5-19", false)]
    [InlineData("S-1-5-20", false)]
    [InlineData("S-1-5-80-1-2-3-4-5", false)]
    [InlineData("S-1-5-90-0-1", false)]
    [InlineData("S-1-5-96-0-1", false)]
    [InlineData("S-1-5-32-544", false)]
    [InlineData("S-1-1-0", false)]
    public void Only_ordinary_accounts_are_people(string sid, bool expected) =>
        Assert.Equal(expected, ProcessInspector.IsAccount(new SecurityIdentifier(sid)));
}
