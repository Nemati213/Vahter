using Vahter.Core.Actions;
using Vahter.Core.Processes;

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

    private static ProcessKey FindKey(Predicate<ProcessSample> match)
    {
        using var source = new NtProcessSnapshotSource(TimeProvider.System);
        return source.Capture().Processes.First(p => match(p)).Key;
    }
}
