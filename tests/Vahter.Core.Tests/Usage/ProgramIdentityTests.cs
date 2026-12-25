using Vahter.Core.Usage;

namespace Vahter.Core.Tests.Usage;

public sealed class ProgramIdentityTests
{
    [Theory]
    [InlineData(@"C:\Program Files\Steam\steam.exe", @"C:\PROGRAM FILES\STEAM\STEAM.EXE")]
    [InlineData(@"C:\Users\me\AppData\Local\Discord\app-1.0.9001\Discord.exe", @"C:\USERS\ME\APPDATA\LOCAL\DISCORD\*\DISCORD.EXE")]
    [InlineData(@"C:\Program Files (x86)\Microsoft\EdgeWebView\Application\159.0.4402.78\msedgewebview2.exe", @"C:\PROGRAM FILES (X86)\MICROSOFT\EDGEWEBVIEW\APPLICATION\*\MSEDGEWEBVIEW2.EXE")]
    [InlineData(@"C:\ServiceHost\v2026.13.0.2\bin\win64\ServiceHost.exe", @"C:\SERVICEHOST\*\SERVICEHOST.EXE")]
    [InlineData(@"C:\ProgramData\Microsoft\Windows Defender\Platform\4.18.25110.5-0\MsMpEng.exe", @"C:\PROGRAMDATA\MICROSOFT\WINDOWS DEFENDER\PLATFORM\*\MSMPENG.EXE")]
    [InlineData(@"C:\Program Files\WindowsApps\Claude_20.3155.1.0_x64__pzs8sxrjxfjjc\app\Claude.exe", @"CLAUDE_PZS8SXRJXFJJC\CLAUDE.EXE")]
    [InlineData(@"D:\WindowsApps\Claude_21.0.0.0_x64__pzs8sxrjxfjjc\Claude.exe", @"CLAUDE_PZS8SXRJXFJJC\CLAUDE.EXE")]
    [InlineData(@"C:\Tools\python3.13.exe", @"C:\TOOLS\PYTHON3.13.EXE")]
    [InlineData(@"\\?\C:\Tools\app.exe", @"C:\TOOLS\APP.EXE")]
    [InlineData(@"\\server\share\app.exe", @"\\SERVER\SHARE\APP.EXE")]
    [InlineData(@"C:\PROGRA~1\App\app.exe", @"C:\PROGRA~1\APP\APP.EXE")]
    public void Key_does_not_depend_on_version(string path, string key) => Assert.Equal(key, ProgramIdentity.FromPath(path)?.Key);

    [Fact]
    public void Same_file_name_in_another_folder_is_another_program() => Assert.NotEqual(
        ProgramIdentity.FromPath(@"C:\One\java.exe")?.Key,
        ProgramIdentity.FromPath(@"C:\Two\java.exe")?.Key);

    [Fact]
    public void Name_and_path_are_kept_as_they_are()
    {
        var program = ProgramIdentity.FromPath(@"C:\Discord\app-1.0.9001\Discord.exe");

        Assert.Equal("Discord.exe", program?.Name);
        Assert.Equal(@"C:\Discord\app-1.0.9001\Discord.exe", program?.Path);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("Registry")]
    public void Without_a_full_path_there_is_no_program(string? path) => Assert.Null(ProgramIdentity.FromPath(path));
}
