using Vahter.Core.Startup;
using Vahter.Core.Tests.Rules;
using Vahter.Core.Usage;

namespace Vahter.Core.Tests.Startup;

/// <summary>Автозагрузка и то, что из неё сейчас работает.</summary>
public sealed class StartupLoadTests : IAsyncDisposable
{
    private const string Chat = @"C:\Apps\Chat\app-1.2.3\chat.exe";
    private const string Browser = @"C:\Apps\browser.exe";
    private static readonly TimeSpan Old = TimeSpan.FromHours(1);

    private readonly Machine _machine = new();
    private readonly List<int> _asked = [];

    public ValueTask DisposeAsync() => _machine.DisposeAsync();

    [Fact]
    public void Program_is_counted_with_everything_it_started()
    {
        _machine.Run(1, Chat, 1, Old);
        _machine.Run(2, @"C:\Apps\Chat\app-1.2.3\helper.exe", 2, Old, parent: 1);
        _machine.Run(3, @"C:\Other\chat.exe", 4, Old);

        // Номер версии в папке у записи и у процесса разный
        var loads = Measure(Entry("a", @"C:\Apps\Chat\app-9.9\chat.exe"), Entry("b", Browser));

        var load = Assert.Single(loads.ById);
        Assert.Equal(("here|a", 2, Machine.Gigabytes(3)), (load.Key, load.Value.Count, load.Value.Total.PrivateBytes));
        Assert.Equal([1, 3], _asked.Order());
    }

    [Fact]
    public void Same_program_listed_twice_takes_its_memory_once()
    {
        _machine.Run(1, Chat, 1, Old);
        _machine.Run(2, Browser, 2, Old, parent: 1);

        var loads = Measure(Entry("a", Chat), Entry("b", Chat), Entry("c", Browser), Entry("off", Browser) with { IsOn = false });

        Assert.Equal(4, loads.ById.Count);
        Assert.Equal((2, Machine.Gigabytes(3)), (loads.On.Count, loads.On.Total.PrivateBytes));
        Assert.Equal(Machine.Gigabytes(2), loads.ById["here|c"].Total.PrivateBytes);
    }

    [Fact]
    public void Switched_off_program_that_works_anyway_is_shown_but_not_summed()
    {
        _machine.Run(1, Browser, 2, Old);
        var loads = Measure(Entry("off", Browser) with { IsOn = false });

        Assert.Equal((1, 0), (loads.ById["here|off"].Count, loads.On.Count));
    }

    [Fact]
    public void What_explorer_runs_does_not_belong_to_the_one_who_started_explorer()
    {
        _machine.Run(1, Browser, 1, Old);
        _machine.Run(2, @"C:\Windows\explorer.exe", 1, Old, parent: 1);
        _machine.Run(3, Chat, 1, Old, parent: 2);

        Assert.Equal(1, Measure(Entry("a", Browser)).ById["here|a"].Count);
    }

    [Fact]
    public void Nothing_is_asked_when_there_is_nobody_to_look_for()
    {
        _machine.Run(1, Browser, 1, Old);
        var loads = Measure(Entry("a", Browser) with { ProgramKeys = [] });

        Assert.Empty(loads.ById);
        Assert.Empty(_asked);
    }

    private static StartupEntry Entry(string name, string path) => new()
    {
        Place = StartupPlace.UserRegistry,
        RawName = name,
        Location = "here",
        Name = name,
        Path = path,
        IsOn = true,
        ProgramKeys = [ProgramIdentity.FromPath(path)!.Key],
    };

    private StartupLoads Measure(params StartupEntry[] entries) => StartupLoad.Measure(entries, _machine.Frame(), key =>
    {
        _asked.Add(key.Pid);
        return _machine.PathOf(key);
    });
}
