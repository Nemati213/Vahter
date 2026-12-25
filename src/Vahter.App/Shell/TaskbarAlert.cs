using System.Windows;
using System.Windows.Shell;
using System.Windows.Threading;

namespace Vahter.App.Shell;

/// <summary>Кнопка на панели задач мигает красным и остаётся красной, пока человек не откроет окно.</summary>
internal sealed class TaskbarAlert
{
    private const int Blinks = 3;

    private readonly TaskbarItemInfo _button = new() { ProgressValue = 1 };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private int _stepsLeft;

    public TaskbarAlert(Window window)
    {
        window.TaskbarItemInfo = _button;
        window.Activated += (_, _) => Stop();
        _timer.Tick += (_, _) => Step();
    }

    public void Start()
    {
        _stepsLeft = Blinks * 2;
        _button.ProgressState = TaskbarItemProgressState.Error;
        _timer.Start();
    }

    public void Stop()
    {
        _timer.Stop();
        _button.ProgressState = TaskbarItemProgressState.None;
    }

    private void Step()
    {
        _stepsLeft--;
        _button.ProgressState = _stepsLeft % 2 == 0 ? TaskbarItemProgressState.Error : TaskbarItemProgressState.None;
        if (_stepsLeft == 0)
            _timer.Stop();
    }
}
