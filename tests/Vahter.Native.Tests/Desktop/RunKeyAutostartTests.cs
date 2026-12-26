using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Vahter.Core.Desktop;
using Vahter.Native.Desktop;

namespace Vahter.Native.Tests.Desktop;

/// <summary>
/// Настоящий реестр, но в отдельном файле: его видит только этот тест, и автозагрузку компьютера он не трогает.
/// </summary>
public sealed class RunKeyAutostartTests : IDisposable
{
    private const string Exe = @"C:\Program Files\Vahter\Vahter.App.exe";

    private readonly string _file = Path.Combine(Path.GetTempPath(), $"vahter-test-{Guid.NewGuid():N}.hiv");
    private readonly RegistryKey _root;
    private readonly RunKeyAutostart _autostart;

    public RunKeyAutostartTests()
    {
        const int AllAccess = 0xF003F;
        Assert.Equal(0, RegLoadAppKey(_file, out var handle, AllAccess, 0, 0));
        _root = RegistryKey.FromHandle(handle);
        _autostart = new RunKeyAutostart(_root, Exe);
    }

    public void Dispose()
    {
        _root.Dispose();
        foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(_file) + "*"))
            File.Delete(file);
    }

    [Fact]
    public void Off_until_someone_turns_it_on()
    {
        Assert.Equal(AutostartState.Off, _autostart.Read());

        Assert.True(_autostart.TrySet(true));
        Assert.Equal(AutostartState.On, _autostart.Read());
        using var run = _root.OpenSubKey(RunKeyAutostart.RunKey)!;
        Assert.Equal($"\"{Exe}\" --tray", run.GetValue(RunKeyAutostart.ValueName));

        Assert.True(_autostart.TrySet(false));
        Assert.Equal(AutostartState.Off, _autostart.Read());
        Assert.Empty(run.GetValueNames());
        Assert.True(_autostart.TrySet(false));
    }

    [Theory]
    [InlineData(2, AutostartState.On)]
    [InlineData(6, AutostartState.On)]
    [InlineData(3, AutostartState.BlockedInWindows)]
    [InlineData(7, AutostartState.BlockedInWindows)]
    public void Decision_made_in_windows_is_respected(byte flag, AutostartState expected)
    {
        _autostart.TrySet(true);
        using var approved = _root.CreateSubKey(RunKeyAutostart.ApprovedKey);
        byte[] decision = [flag, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8];
        approved.SetValue(RunKeyAutostart.ValueName, decision, RegistryValueKind.Binary);
        Assert.Equal(expected, _autostart.Read());

        // Включили в Vahter ещё раз: решение, принятое в Windows, остаётся как было
        Assert.True(_autostart.TrySet(true));
        Assert.Equal(decision, approved.GetValue(RunKeyAutostart.ValueName));
        Assert.Equal(expected, _autostart.Read());
    }

    [Fact]
    public void Another_copy_is_told_apart_and_replaced()
    {
        new RunKeyAutostart(_root, @"D:\Old\Vahter.App.exe").TrySet(true);
        Assert.Equal(AutostartState.AnotherCopy, _autostart.Read());

        Assert.True(_autostart.TrySet(true));
        Assert.Equal(AutostartState.On, _autostart.Read());
    }

    [Fact]
    public void Refusal_of_windows_is_an_ordinary_answer()
    {
        using (_root.CreateSubKey(RunKeyAutostart.RunKey))
        {
        }

        using var readOnly = _root.OpenSubKey("Software", writable: false)!;
        var refused = new RunKeyAutostart(readOnly, Exe);

        Assert.False(refused.TrySet(true));
        Assert.Equal(AutostartState.Off, refused.Read());
    }

    [DllImport("advapi32.dll", EntryPoint = "RegLoadAppKeyW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int RegLoadAppKey(string file, out SafeRegistryHandle key, int access, uint options, uint reserved);
}
