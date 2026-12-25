using Vahter.Core.Actions;
using Vahter.Core.Processes;

namespace Vahter.Native.Tests;

public sealed class ProcessDescriberTests
{
    private readonly ProcessDescriber _describer = new();

    [Fact]
    public void Description_is_read_from_file_and_cached()
    {
        using var target = TestTargetProcess.Start();

        var description = _describer.Describe(target.Key);

        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "Vahter.TestTarget.exe"), description.ImagePath, ignoreCase: true);
        Assert.Equal("Vahter.TestTarget", description.ProductDescription);
        Assert.Same(description, _describer.Describe(target.Key));
    }

    [Fact]
    public void Exited_process_is_remembered_until_forgotten()
    {
        using var target = TestTargetProcess.Start();
        var description = _describer.Describe(target.Key);
        using (var process = new ProcessAccess().OpenVerified(target.Key, ProcessRights.Terminate))
            process?.Terminate();
        Assert.True(target.WaitForExit(TimeSpan.FromSeconds(30)));

        Assert.Same(description, _describer.Describe(target.Key));
        _describer.Forget([target.Key]);
        Assert.Equal(ProcessDescription.Unknown, _describer.Describe(target.Key));
    }

    [Fact]
    public void All_processes_are_described_from_many_threads_without_exceptions()
    {
        using var source = new NtProcessSnapshotSource(TimeProvider.System);
        var keys = source.Capture().Processes.Select(p => p.Key).Append(new ProcessKey(0, 0)).Append(new ProcessKey(-1, 0)).ToList();

        Parallel.ForEach([.. keys, .. keys], key => Assert.NotNull(_describer.Describe(key)));

        Assert.Equal(Environment.ProcessPath, _describer.Describe(CurrentProcessKey.Get()).ImagePath, ignoreCase: true);
        Assert.True(keys.Count(key => _describer.Describe(key).ImagePath is not null) > keys.Count / 2);
    }
}
