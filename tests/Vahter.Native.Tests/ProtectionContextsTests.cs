using System.Diagnostics;

namespace Vahter.Native.Tests;

public sealed class ProtectionContextsTests
{
    private static readonly string[] Spoofed = ["SystemRoot", "windir", "SystemDrive", "ProgramFiles", "ProgramW6432", "ProgramData", "ALLUSERSPROFILE"];

    [Fact]
    public void Context_describes_this_process_and_this_machine()
    {
        var context = ProtectionContexts.Create();

        using var self = Process.GetCurrentProcess();
        Assert.Equal(self.Id, context.SelfPid);
        Assert.Equal(self.SessionId, context.SessionId);
        Assert.Equal(Path.GetDirectoryName(Environment.SystemDirectory), context.WindowsDirectory, ignoreCase: true);
        Assert.True(Directory.Exists(context.ProgramFilesDirectory));
        Assert.True(Directory.Exists(Path.Combine(context.ProgramDataDirectory, "Microsoft")));
    }

    [Fact]
    public void Folders_do_not_depend_on_environment_variables()
    {
        var expected = ProtectionContexts.Create();
        var saved = Spoofed.ToDictionary(x => x, Environment.GetEnvironmentVariable);
        try
        {
            foreach (var name in Spoofed)
                Environment.SetEnvironmentVariable(name, name == "SystemDrive" ? "Q:" : @"Q:\Fake");

            var context = ProtectionContexts.Create();

            Assert.Equal(expected.WindowsDirectory, context.WindowsDirectory);
            Assert.Equal(expected.ProgramFilesDirectory, context.ProgramFilesDirectory);
            Assert.Equal(expected.ProgramDataDirectory, context.ProgramDataDirectory);
        }
        finally
        {
            foreach (var (name, value) in saved)
                Environment.SetEnvironmentVariable(name, value);
        }
    }

    [Fact]
    public void Program_that_started_this_process_is_an_ancestor()
    {
        using var source = new NtProcessSnapshotSource(TimeProvider.System);
        var processes = source.Capture().Processes;
        var self = processes.Single(p => p.Key == CurrentProcessKey.Get());
        var parent = processes.FirstOrDefault(p => p.Key.Pid == self.ParentPid && p.Key.CreateTime <= self.Key.CreateTime);
        Assert.SkipWhen(parent is null || parent.SessionId == 0, "Запустивший тесты уже завершился или это служба");

        Assert.Equal(parent.Key, ProtectionContexts.Create().Ancestors.First());
    }
}
