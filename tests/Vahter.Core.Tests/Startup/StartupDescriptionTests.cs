using Vahter.Core.Startup;

namespace Vahter.Core.Tests.Startup;

/// <summary>Описания, по которым запускают планировщик и приложения из Магазина.</summary>
public sealed class StartupDescriptionTests
{
    private static readonly string[] Me = ["S-1-5-21-1-2-3-1001", @"PC\me", "me"];

    [Theory]
    [InlineData("<LogonTrigger><Enabled>true</Enabled></LogonTrigger>", true)]
    [InlineData("<BootTrigger />", true)]
    [InlineData(@"<LogonTrigger><UserId>pc\ME</UserId></LogonTrigger>", true)]
    [InlineData("<LogonTrigger><Enabled>false</Enabled></LogonTrigger>", false)]
    [InlineData("<LogonTrigger><Enabled>false</Enabled></LogonTrigger><BootTrigger />", true)]
    public void Task_that_runs_at_logon_is_found(string triggers, bool isOn)
    {
        var task = StartupTask.Parse(Task(triggers, "<Exec><Command> %windir%\\a.exe </Command><Arguments>/x /y</Arguments></Exec>"), Me);

        Assert.Equal(new StartupTask(isOn, @"%windir%\a.exe", "/x /y"), task);
    }

    [Theory]
    [InlineData("<CalendarTrigger><Enabled>true</Enabled></CalendarTrigger>")]
    [InlineData(@"<LogonTrigger><UserId>PC\somebody</UserId></LogonTrigger>")]
    [InlineData("")]
    public void Other_tasks_are_not_startup(string triggers) => Assert.Null(StartupTask.Parse(Task(triggers, "<Exec><Command>a.exe</Command></Exec>"), Me));

    [Fact]
    public void Task_without_a_file_and_a_broken_one()
    {
        Assert.Equal(new StartupTask(true, null, ""), StartupTask.Parse(Task("<LogonTrigger />", "<ComHandler><ClassId>{1}</ClassId></ComHandler>"), Me));
        Assert.Null(StartupTask.Parse("<Task><Triggers><LogonTrigger", Me));
    }

    [Theory]
    [InlineData(@"\OneDrive Startup Task-S-1-5-21-11-22-33-1001", "OneDrive Startup Task")]
    [InlineData(@"\Microsoft\Office\Office Updates 2.0", "Office Updates 2.0")]
    [InlineData(@"\S-1-5-21-11", "S-1-5-21-11")]
    public void Name_of_a_task_is_for_a_human(string path, string name) => Assert.Equal(name, StartupTask.NameOf(path));

    [Fact]
    public void Store_application_says_what_it_starts()
    {
        var found = StoreStartup.Parse("""
            <Package xmlns="p" xmlns:uap5="u" xmlns:desktop="d">
              <Applications>
                <Application Id="App" Executable="app\Chat.exe">
                  <Extensions>
                    <uap5:Extension Category="windows.startupTask" Executable="tray\Tray.exe">
                      <uap5:StartupTask TaskId="Tray" Enabled="true" DisplayName="Chat tray" />
                    </uap5:Extension>
                    <desktop:Extension Category="windows.startupTask"><desktop:StartupTask TaskId="Main" DisplayName="ms-resource:Name" /></desktop:Extension>
                    <uap5:Extension Category="windows.protocol"><uap5:StartupTask TaskId="No" /></uap5:Extension>
                  </Extensions>
                </Application>
              </Applications>
            </Package>
            """);

        Assert.Equal([("Tray", "Chat tray"), ("Main", "ms-resource:Name")], found.Select(x => (x.TaskId, x.Name)));
        Assert.Equal([@"tray\Tray.exe", @"app\Chat.exe"], found[0].Files);
        Assert.Equal([@"app\Chat.exe"], found[1].Files);
        Assert.Empty(StoreStartup.Parse("<Package"));
    }

    private static string Task(string triggers, string action) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <Triggers>{triggers}</Triggers>
          <Settings><Enabled>true</Enabled></Settings>
          <Actions Context="Author">{action}</Actions>
        </Task>
        """;
}
