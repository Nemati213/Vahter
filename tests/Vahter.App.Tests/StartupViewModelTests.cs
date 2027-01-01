using Vahter.App.Resources;
using Vahter.App.ViewModels;
using Vahter.Core.Memory;
using Vahter.Core.Monitoring;
using Vahter.Core.Startup;
using Vahter.Core.Usage;

namespace Vahter.App.Tests;

public sealed class StartupViewModelTests : IDisposable
{
    private const string Chat = @"C:\Apps\chat.exe";
    private const string Browser = @"C:\Apps\browser.exe";

    private readonly FakePlatform _platform = new();
    private readonly QueuedUi _ui = new();
    private readonly StartupViewModel _model;

    public StartupViewModelTests()
    {
        _model = new StartupViewModel(_platform.Startup, _platform, _platform, new NoIcons(), _ui);
        _platform.Startup.Entries =
        [
            Entry("Браузер", Browser, isOn: false),
            Entry("Чат", Chat) with { Company = "Chat Inc." },
            Entry("Забытая", @"C:\gone.exe") with { IsFileMissing = true },
            Entry("Уборка", null) with { IsOnce = true, Place = StartupPlace.MachineRegistry },
        ];
    }

    public void Dispose() => _model.Dispose();

    [Fact]
    public void Nothing_is_read_until_the_page_is_open()
    {
        Show((1, "chat.exe", Chat, 300));
        Assert.Equal(0, _platform.Startup.Reads);
        Assert.Equal(Strings.StartupReading, _model.EmptyText);

        Open(4);
        Assert.Equal(1, _platform.Startup.Reads);

        // Открыли снова: могли выключить и не в Vahter
        _model.SetShown(false);
        _platform.Startup.Entries = [Entry("Чат", Chat)];
        Open(1);
        Assert.Equal(2, _platform.Startup.Reads);
    }

    [Fact]
    public void Row_says_whether_it_is_on_where_from_and_how_much_it_takes()
    {
        Show((1, "chat.exe", Chat, 300), (2, "browser.exe", Browser, 900));
        Open(4);

        // Включённые сверху, хотя выключенный браузер больше всех
        Assert.Equal(["Чат", "Забытая", "Уборка", "Браузер"], _model.Rows.Select(row => row.NameText));
        Assert.Equal(["включено", "включено", "один раз", "выключено"], _model.Rows.Select(row => row.StateText));
        Assert.Equal(["300,0 МБ", "не работает", "—", "900,0 МБ"], _model.Rows.Select(row => row.ResidentText));
        Assert.Equal(["", "файла нет", "", ""], _model.Rows.Select(row => row.NoteText));
        Assert.Equal(("реестр, только для вас", @"HKCU\Run\Чат", "Chat Inc."), (_model.Rows[0].PlaceText, _model.Rows[0].PlaceTip, _model.Rows[0].CompanyText));
        Assert.Equal("Забытая, включено, файла нет", _model.Rows[1].SpokenName);
        Assert.Equal("Включено 3 из 4. Из включённых сейчас работают 1, вместе занимают в оперативке 300,0 МБ", _model.SummaryText);
        Assert.Equal("", _model.EmptyText);
    }

    [Fact]
    public void Rows_keep_their_places_while_numbers_change()
    {
        _platform.Startup.Entries = [Entry("Браузер", Browser), Entry("Чат", Chat)];
        Show((1, "chat.exe", Chat, 300), (2, "browser.exe", Browser, 200));
        Open(2);
        Assert.Equal(["Чат", "Браузер"], _model.Rows.Select(row => row.NameText));

        Show((1, "chat.exe", Chat, 100), (2, "browser.exe", Browser, 900));
        _ui.RunUntil(() => _model.Rows[1].ResidentText == "900,0 МБ");
        Assert.Equal(["Чат", "Браузер"], _model.Rows.Select(row => row.NameText));
    }

    [Fact]
    public void Before_the_first_frame_nobody_says_that_a_program_is_not_running()
    {
        Open(4);

        Assert.All(_model.Rows, row => Assert.Equal("—", row.ResidentText));
        Assert.Equal("Включено 3 из 4", _model.SummaryText);
    }

    [Fact]
    public void Search_looks_at_everything_that_is_shown()
    {
        Open(4);

        foreach (var (text, name) in new[] { ("чат", "Чат"), ("CHAT INC", "Чат"), ("gone", "Забытая") })
        {
            _model.Search = text;
            Assert.Equal(name, Assert.Single(_model.Rows).NameText);
        }

        _model.Search = "нет такой";
        Assert.Empty(_model.Rows);
        Assert.Equal(Format.Text(Strings.SearchEmpty, "нет такой"), _model.EmptyText);
        _model.Search = "";
        Assert.Equal(4, _model.Rows.Count);
    }

    [Fact]
    public void What_was_not_read_is_named()
    {
        Open(4);
        Assert.Equal("", _model.ProblemText);

        _model.SetShown(false);
        _platform.Startup.Entries = [];
        _platform.Startup.Unread = [StartupPlace.Scheduler, StartupPlace.StoreApp];
        _model.SetShown(true);
        _ui.RunUntil(() => _model.ProblemText.Length > 0);

        Assert.Equal("Прочитать не удалось: планировщик заданий, приложение из Магазина. Там может быть что-то ещё", _model.ProblemText);
        Assert.Equal(Strings.StartupEmpty, _model.EmptyText);
    }

    [Fact]
    public void Every_place_has_its_own_words()
    {
        var words = Enum.GetValues<StartupPlace>().Select(Lists.StartupRow.NameOf).ToList();
        Assert.Equal(words.Count, words.Distinct().Count());
    }

    private static StartupEntry Entry(string name, string? path, bool isOn = true) => new()
    {
        Place = StartupPlace.UserRegistry,
        RawName = name,
        Location = @"HKCU\Run",
        Name = name,
        Path = path,
        Command = path,
        IsOn = isOn,
        ProgramKeys = path is null ? [] : [ProgramIdentity.FromPath(path)!.Key],
    };

    private void Open(int rows)
    {
        _model.SetShown(true);
        _ui.RunUntil(() => _model.Rows.Count == rows && _model.SummaryText.Length > 0);
    }

    private void Show(params (int Pid, string Name, string Path, int Megabytes)[] processes)
    {
        foreach (var (pid, _, path, _) in processes)
            _platform.Paths[Tree.Key(pid)] = path;
        _platform.Show(new MonitorFrame(
            DateTime.UnixEpoch, Tree.Of([.. processes.Select(x => (x.Pid, 0, x.Name, x.Megabytes))]), [], default, MemoryPressure.None));
    }
}
