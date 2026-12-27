namespace Vahter.Core.Tests.Rules;

public sealed class WatchedProgramTests : IAsyncDisposable
{
    private static readonly TimeSpan Old = TimeSpan.FromHours(1);

    private readonly Machine _machine = new();

    public ValueTask DisposeAsync() => _machine.DisposeAsync();

    [Fact]
    public void Children_belong_to_the_program_and_same_names_do_not_mix()
    {
        _machine.Run(1, Machine.Editor, 1, Old);
        _machine.Run(2, @"C:\Apps\Editor\helper.exe", 2, TimeSpan.FromMinutes(5), parent: 1);
        _machine.Run(3, @"D:\Other\editor.exe", 4, Old);

        var programs = _machine.Programs();

        Assert.Equal([Machine.Gigabytes(4), Machine.Gigabytes(3)], programs.Select(x => x.PrivateBytes));
        Assert.Equal(["editor.exe", "editor.exe"], programs.Select(x => x.Name));
        Assert.Equal(2, programs.Select(x => x.Key).Distinct().Count());
        Assert.All(programs, x => Assert.Equal(x.Key, x.Identity!.Key));
    }

    [Fact]
    public void Every_run_of_node_stays_alone_and_cannot_have_its_own_rule()
    {
        _machine.Run(1, @"C:\Program Files\nodejs\node.exe", 1, Old);
        _machine.Run(2, @"C:\Program Files\nodejs\node.exe", 2, Old);

        var programs = _machine.Programs();

        Assert.Equal(2, programs.Count);
        Assert.All(programs, x => Assert.True(x.IsManyInside && x.Identity is null));
    }

    [Fact]
    public void Kernel_is_left_out_and_a_program_without_a_path_is_kept()
    {
        _machine.Run(1, "Memory Compression", 5, Old);
        _machine.Run(2, "vmmemWSL", 6, Old);

        var program = Assert.Single(_machine.Programs());
        Assert.Equal("vmmemWSL", program.Name);
        Assert.Null(program.Identity);
    }
}
