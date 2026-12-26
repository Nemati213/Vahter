using System.IO;
using Vahter.App.Resources;
using Vahter.App.Shell;
using Vahter.App.ViewModels;
using Vahter.Core.Desktop;
using Vahter.Tests.Shared;

namespace Vahter.App.Tests;

public sealed class TrayTests : IDisposable
{
    private readonly SteppedTime _time = new();
    private readonly QueuedUi _ui = new();
    private readonly FakeTray _icon = new() { IsAvailable = true };
    private readonly FakeSettings _settings = new();
    private readonly FakeDialogs _dialogs = new(true);
    private readonly TrayPresence _tray;
    private int _homeless;

    public TrayTests()
    {
        _tray = new TrayPresence(_icon, _settings, _dialogs, _ui, _time);
        _tray.Homeless += () => _homeless++;
    }

    public void Dispose() => _tray.Dispose();

    [Fact]
    public void Icon_is_put_at_once_with_russian_menu()
    {
        _tray.Start();

        Assert.True(_tray.IsShown);
        Assert.Equal(new TrayTexts("Vahter", "Открыть", "Выход"), _icon.Texts);
        Assert.Equal((1, 0), (_icon.Attempts, _homeless));
    }

    [Fact]
    public void Late_taskbar_is_waited_for()
    {
        // Сразу после входа в Windows панели задач ещё нет
        _icon.IsAvailable = false;
        _tray.Start();
        Retry(times: 5);
        Assert.False(_tray.IsShown);

        _icon.IsAvailable = true;
        Retry(times: 1);
        Assert.Equal((true, 0), (_tray.IsShown, _homeless));
    }

    [Fact]
    public void Without_the_icon_the_window_is_called_back()
    {
        _icon.IsAvailable = false;
        _tray.Start();
        Retry(times: TrayPresence.MaxAttempts - 2);
        Assert.Equal(0, _homeless);

        Retry(times: 1);
        Assert.Equal(1, _homeless);
        Assert.Equal(TrayPresence.MaxAttempts, _icon.Attempts);
    }

    [Fact]
    public void Icon_returns_after_explorer_restarts()
    {
        _tray.Start();
        _icon.IsAvailable = false;
        _icon.Vanish();
        _ui.RunUntil(() => _icon.Attempts == 2);
        Assert.False(_tray.IsShown);

        _icon.IsAvailable = true;
        Retry(times: 1);
        Assert.Equal((true, 0), (_tray.IsShown, _homeless));
    }

    [Fact]
    public async Task First_time_is_explained_and_the_second_is_not()
    {
        Assert.Equal(CloseAnswer.Hide, await _tray.AskBeforeHidingAsync());
        Assert.Equal(CloseAnswer.Hide, await _tray.AskBeforeHidingAsync());

        Assert.Equal(1, _dialogs.TrayExplained);
        Assert.True(_settings.IsTrayExplained);
    }

    [Fact]
    public async Task Unread_explanation_is_repeated()
    {
        _dialogs.OnClose = CloseAnswer.Stay;
        Assert.Equal(CloseAnswer.Stay, await _tray.AskBeforeHidingAsync());
        Assert.False(_settings.IsTrayExplained);

        _dialogs.OnClose = CloseAnswer.Exit;
        Assert.Equal(CloseAnswer.Exit, await _tray.AskBeforeHidingAsync());
        Assert.Equal(2, _dialogs.TrayExplained);
    }

    [Fact]
    public void Settings_survive_a_restart_and_a_broken_file()
    {
        var folder = Directory.CreateTempSubdirectory("vahter-test-");
        try
        {
            var file = Path.Combine(folder.FullName, "settings.json");
            Assert.False(new JsonAppSettings(file).IsTrayExplained);
            new JsonAppSettings(file).IsTrayExplained = true;
            Assert.True(new JsonAppSettings(file).IsTrayExplained);
            Assert.Single(folder.GetFiles());

            File.WriteAllText(file, "{");
            Assert.False(new JsonAppSettings(file).IsTrayExplained);

            // Записать некуда: до конца работы настройка всё равно действует
            var lost = new JsonAppSettings(Path.Combine(folder.FullName, "missing", "settings.json")) { IsTrayExplained = true };
            Assert.True(lost.IsTrayExplained);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Autostart_changes_only_by_hand()
    {
        var autostart = new FakeAutostart();
        var notice = new Notice();
        var settings = new SettingsViewModel(autostart, new DemoService(), notice);
        settings.Refresh();
        Assert.False(settings.IsAutostart);
        Assert.Empty(autostart.Asked);

        settings.IsAutostart = true;
        Assert.Equal([true], autostart.Asked);
        Assert.Equal("", settings.AutostartNote);

        // Выключили в «Диспетчере задач»: флажок стоит, а рядом сказано, почему он не работает
        autostart.State = AutostartState.BlockedInWindows;
        settings.Refresh();
        Assert.True(settings.IsAutostart);
        Assert.Equal(Strings.AutostartBlocked, settings.AutostartNote);
        Assert.Equal([true], autostart.Asked);

        autostart.State = AutostartState.AnotherCopy;
        settings.Refresh();
        Assert.False(settings.IsAutostart);
        Assert.Equal(Strings.AutostartAnotherCopy, settings.AutostartNote);
        Assert.False(notice.IsOpen);
    }

    [Fact]
    public void Refused_autostart_does_not_pretend_to_be_on()
    {
        var notice = new Notice();
        var settings = new SettingsViewModel(new FakeAutostart { IsRefused = true }, new DemoService(), notice) { IsAutostart = true };

        Assert.False(settings.IsAutostart);
        Assert.Equal(Strings.AutostartFailed, notice.Message);
    }

    [Fact]
    public void Settings_tell_what_the_service_may_do()
    {
        var service = new DemoService();
        var settings = new SettingsViewModel(new FakeAutostart(), service, new Notice());
        settings.Refresh();
        Assert.Equal(Strings.SettingsServiceOff, settings.ServiceText);

        service.ActionsEnabled = true;
        settings.Refresh();
        Assert.Equal(Strings.SettingsServiceOn, settings.ServiceText);

        service.Error = Core.Ipc.ServiceError.Unavailable;
        settings.Refresh();
        Assert.Equal(Strings.ServiceUnavailable, settings.ServiceText);
    }

    private void Retry(int times)
    {
        for (var i = 0; i < times; i++)
        {
            var before = _icon.Attempts;
            _time.Expire(TrayPresence.RetryInterval);
            _ui.RunUntil(() => _icon.Attempts > before);
        }
    }
}
