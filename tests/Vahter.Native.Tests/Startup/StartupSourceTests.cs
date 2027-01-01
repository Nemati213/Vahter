using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Vahter.Core.Startup;
using Vahter.Native.Startup;

namespace Vahter.Native.Tests.Startup;

/// <summary>
/// Настоящий реестр, но в отдельном файле, и своя папка вместо «Автозагрузки». Автозагрузку компьютера тесты только читают.
/// </summary>
public sealed class StartupSourceTests : IDisposable
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    private const string AppModel = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\";

    private readonly string _file = Path.Combine(Path.GetTempPath(), $"vahter-test-{Guid.NewGuid():N}.hiv");
    private readonly TargetFolder _folder = new();
    private readonly RegistryKey _root;
    private readonly RegistryKey _user;
    private readonly RegistryKey _machine;
    private readonly StartupDecisions _decisions;
    private readonly string _target;

    public StartupSourceTests()
    {
        const int AllAccess = 0xF003F;
        Assert.Equal(0, RegLoadAppKey(_file, out var handle, AllAccess, 0, 0));
        _root = RegistryKey.FromHandle(handle);
        _user = _root.CreateSubKey("user");
        _machine = _root.CreateSubKey("machine");
        _decisions = new StartupDecisions(_user, _machine);
        _target = _folder.AddTarget("My Apps", "Vahter.TestTarget.exe");
    }

    public void Dispose()
    {
        _user.Dispose();
        _machine.Dispose();
        _root.Dispose();
        foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(_file) + "*"))
            File.Delete(file);
        _folder.Dispose();
    }

    [Fact]
    public void Registry_entry_is_described_by_its_file()
    {
        Set(_user, Run, "raw_name_123", $"{_target} --tray");
        Set(_user, Run, "", "nobody.exe");

        var entry = Assert.Single(RunKeys.ReadUser(_user, _decisions));
        Assert.Equal((StartupPlace.UserRegistry, "raw_name_123", @"HKCU\" + Run), (entry.Place, entry.RawName, entry.Location));
        Assert.Equal((_target, "Vahter.TestTarget", $"{_target} --tray"), (entry.Path, entry.Name, entry.Command));
        Assert.True(entry is { IsOn: true, IsOnce: false, IsFileMissing: false });
        Assert.Single(entry.ProgramKeys);
    }

    [Fact]
    public void Environment_is_filled_in_and_a_missing_file_is_noticed()
    {
        Set(_user, Run, "shell", @"%windir%\System32\cmd.exe /c del x");
        Set(_user, Run, "bare", "rundll32 x.dll,Run");
        Set(_user, Run, "gone", @"""C:\No Such Folder\gone.exe"" /min");

        var entries = RunKeys.ReadUser(_user, _decisions).ToDictionary(x => x.RawName);
        Assert.Equal(Path.Combine(Environment.SystemDirectory, "cmd.exe"), entries["shell"].Path, ignoreCase: true);
        Assert.Equal(Path.Combine(Environment.SystemDirectory, "rundll32.exe"), entries["bare"].Path, ignoreCase: true);

        // Что внутри cmd, неизвестно: ни имени, ни издателя от самого cmd.exe быть не должно
        Assert.Equal(("shell", null), (entries["shell"].Name, entries["shell"].Company));
        Assert.Empty(entries["shell"].ProgramKeys);
        Assert.Equal((true, "gone", @"C:\No Such Folder\gone.exe"), (entries["gone"].IsFileMissing, entries["gone"].Name, entries["gone"].Path));
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(0, true)]
    [InlineData(3, false)]
    [InlineData(1, false)]
    public void Decision_made_in_windows_is_shown(byte flag, bool isOn)
    {
        const string Run32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
        Set(_user, Run, "a", _target);
        Set(_machine, Run, "a", _target);
        Set(_machine, Run32, "a", _target);
        Decide(_user, "Run", "a", flag);
        Decide(_machine, "Run32", "a", flag);

        Assert.Equal(isOn, Assert.Single(RunKeys.ReadUser(_user, _decisions)).IsOn);

        // У одинаковых имён в соседних разделах решения разные
        Assert.Equal([(@"HKLM\" + Run, true), (@"HKLM\" + Run32, isOn)], RunKeys.ReadMachine(_machine, _decisions).Select(x => (x.Location, x.IsOn)));
    }

    [Fact]
    public void One_time_entries_and_policy_are_told_apart()
    {
        Set(_machine, Run + "Once", "!*clean", _target);
        Set(_user, @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer\Run", "1", _target);

        var once = Assert.Single(RunKeys.ReadMachine(_machine, _decisions));
        Assert.True(once is { IsOnce: true, IsOn: true, RawName: "!*clean" });
        Assert.Equal(StartupPlace.Policy, Assert.Single(RunKeys.ReadUser(_user, _decisions)).Place);
    }

    [Fact]
    public void Folder_shows_where_the_shortcut_leads()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder.Root, "Автозагрузка")).FullName;
        File.WriteAllText(Path.Combine(folder, "desktop.ini"), "");
        File.WriteAllText(Path.Combine(folder, "broken.lnk"), "это не ярлык");
        CreateShortcut(Path.Combine(folder, "Мой ярлык.lnk"), _target, "--tray on");
        Decide(_user, "StartupFolder", "Мой ярлык.lnk", 3);

        var entries = StartupFolder.Read(StartupPlace.UserFolder, folder, _decisions).ToDictionary(x => x.Name);
        Assert.Equal(["broken", "Мой ярлык"], entries.Keys.Order(StringComparer.Ordinal));
        var entry = entries["Мой ярлык"];
        Assert.Equal((_target, $"\"{_target}\" --tray on", false), (entry.Path, entry.Command, entry.IsOn));
        Assert.Equal((null, true), (entries["broken"].Path, entries["broken"].IsOn));

        Assert.Empty(StartupFolder.Read(StartupPlace.UserFolder, Path.Combine(_folder.Root, "нет такой"), _decisions));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    [InlineData(4, true)]
    public void Store_application_is_read_from_its_own_package(int state, bool isOn)
    {
        var package = Directory.CreateDirectory(Path.Combine(_folder.Root, "Chat")).FullName;
        File.WriteAllText(Path.Combine(package, "AppxManifest.xml"), """
            <Package><Applications><Application Executable="app/Chat.exe"><Extensions>
              <Extension Category="windows.startupTask"><StartupTask TaskId="Main" DisplayName="Мой чат" /></Extension>
              <Extension Category="windows.startupTask"><StartupTask TaskId="Unknown" DisplayName="Windows о ней не знает" /></Extension>
            </Extensions></Application></Applications></Package>
            """);
        using (var packages = _user.CreateSubKey(AppModel + @"Repository\Packages\Maker.Chat_1.2.3.0_x64__abc"))
            packages.SetValue("PackageRootFolder", package);

        // Картинки того же приложения: описания в этой папке нет
        using (var packages = _user.CreateSubKey(AppModel + @"Repository\Packages\Maker.Chat_1.2.3.0_neutral_split.scale-100_abc"))
            packages.SetValue("PackageRootFolder", Path.Combine(_folder.Root, "нет такой"));
        foreach (var task in new[] { "Main", "LeftFromOldVersion" })
        {
            using var key = _user.CreateSubKey($@"{AppModel}SystemAppData\Maker.Chat_abc\{task}");
            key.SetValue("State", state);
        }

        var entry = Assert.Single(StoreApps.Read(_user));
        Assert.Equal(("Мой чат", "Main", isOn, Path.Combine(package, @"app\Chat.exe")), (entry.Name, entry.RawName, entry.IsOn, entry.Path));
    }

    [Fact]
    public void Startup_of_this_computer_is_read_whole()
    {
        var report = new StartupSource().Read();

        Assert.Empty(report.Unread);
        Assert.Equal(report.Entries.Count, report.Entries.Select(x => x.Id).Distinct().Count());
        Assert.All(report.Entries, x => Assert.False(string.IsNullOrWhiteSpace(x.Name)));
        Assert.DoesNotContain(report.Entries, x => x.RawName.StartsWith(@"\Microsoft\Windows\", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(report.Entries, x => x.Name.StartsWith("ms-resource", StringComparison.OrdinalIgnoreCase));
    }

    private static void Set(RegistryKey hive, string path, string name, string command)
    {
        using var key = hive.CreateSubKey(path);
        key.SetValue(name, command);
    }

    private static void Decide(RegistryKey hive, string kind, string name, byte flag)
    {
        using var key = hive.CreateSubKey(Approved + kind);
        key.SetValue(name, new byte[] { flag, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8 }, RegistryValueKind.Binary);
    }

    private static void CreateShortcut(string file, string target, string arguments)
    {
        var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!)!;
        var link = Call(shell, "CreateShortcut", BindingFlags.InvokeMethod, file)!;
        Call(link, "TargetPath", BindingFlags.SetProperty, target);
        Call(link, "Arguments", BindingFlags.SetProperty, arguments);
        Call(link, "Save", BindingFlags.InvokeMethod);

        static object? Call(object on, string name, BindingFlags how, params object[] arguments) =>
            on.GetType().InvokeMember(name, how, null, on, arguments, null);
    }

    [DllImport("advapi32.dll", EntryPoint = "RegLoadAppKeyW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int RegLoadAppKey(string file, out SafeRegistryHandle key, int access, uint options, uint reserved);
}
