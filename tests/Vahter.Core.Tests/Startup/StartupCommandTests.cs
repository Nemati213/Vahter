using Vahter.Core.Startup;

namespace Vahter.Core.Tests.Startup;

public sealed class StartupCommandTests
{
    [Theory]
    [InlineData(@"""C:\Apps\My Chat\chat.exe"" --hidden  -a", @"C:\Apps\My Chat\chat.exe", "--hidden  -a")]
    [InlineData(@"  ""C:\Apps\chat.exe""", @"C:\Apps\chat.exe", "")]
    [InlineData(@"""C:\Apps\chat.exe", @"C:\Apps\chat.exe", "")]
    [InlineData(@"C:\chat.exe -silent", @"C:\chat.exe", "-silent")]
    [InlineData("rundll32 shell32.dll,Run", "rundll32", "shell32.dll,Run")]
    [InlineData("", "", "")]
    public void File_and_arguments_are_told_apart(string command, string path, string arguments) =>
        Assert.Equal(new StartupCommand(path, arguments), StartupCommand.Parse(command, _ => false));

    [Theory]
    [InlineData(@"C:\Program Files\Docker\Docker Desktop.exe", @"C:\Program Files\Docker\Docker Desktop.exe", "")]
    [InlineData(@"C:\Program Files\Docker\Docker Desktop.exe --tray on", @"C:\Program Files\Docker\Docker Desktop.exe", "--tray on")]
    [InlineData(@"C:\Program Files\Docker\Docker Desktop --tray", @"C:\Program Files\Docker\Docker Desktop.exe", "--tray")]
    public void Path_with_spaces_and_without_quotes_is_looked_up_like_windows_does(string command, string path, string arguments) =>
        Assert.Equal(
            new StartupCommand(path, arguments),
            StartupCommand.Parse(command, file => file == @"C:\Program Files\Docker\Docker Desktop.exe"));

    [Theory]
    [InlineData(@"C:\Program Files\Gone\old app.exe", "")]
    [InlineData(@"C:\Program Files\Gone\old app.exe /min", "/min")]
    public void Path_of_a_missing_file_is_still_seen(string command, string arguments) =>
        Assert.Equal(new StartupCommand(@"C:\Program Files\Gone\old app.exe", arguments), StartupCommand.Parse(command, _ => false));

    [Fact]
    public void Updater_is_known_by_the_program_it_starts()
    {
        var command = new StartupCommand(@"C:\Apps\Discord\Update.exe", "--processStart Discord.exe");

        Assert.True(command.IsOnlyLauncher);
        Assert.False(command.IsShell);
        Assert.Equal([@"C:\APPS\DISCORD\*\DISCORD.EXE"], command.FindProgramKeys());
    }

    [Theory]
    [InlineData("")]
    [InlineData("--processStart")]
    [InlineData(@"--processStart ..\other.exe")]
    public void Updater_without_a_program_is_just_a_program(string arguments)
    {
        var command = new StartupCommand(@"C:\Apps\Discord\Update.exe", arguments);

        Assert.False(command.IsOnlyLauncher);
        Assert.Equal([@"C:\APPS\DISCORD\UPDATE.EXE"], command.FindProgramKeys());
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\cmd.exe")]
    [InlineData(@"C:\Windows\System32\rundll32.exe")]
    [InlineData(@"C:\Program Files\nodejs\node.exe")]
    public void Nobody_knows_what_is_inside_a_shell(string path)
    {
        var command = new StartupCommand(path, "/c something");

        Assert.True(command is { IsShell: true, IsOnlyLauncher: true });
        Assert.Empty(command.FindProgramKeys());
    }

    [Fact]
    public void Empty_command_means_nothing()
    {
        Assert.False(new StartupCommand("", "").IsOnlyLauncher);
        Assert.Empty(new StartupCommand("", "").FindProgramKeys());
    }
}
