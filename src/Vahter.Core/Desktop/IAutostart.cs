namespace Vahter.Core.Desktop;

public enum AutostartState
{
    Off,
    On,

    /// <summary>Включено в Vahter, но человек выключил его в «Диспетчере задач» или «Параметрах». Последнее слово за ними.</summary>
    BlockedInWindows,

    /// <summary>Вместе с Windows запускается Vahter из другой папки.</summary>
    AnotherCopy,
}

/// <summary>Запуск вместе с Windows. Выключен, пока его не включит человек.</summary>
public interface IAutostart
{
    /// <summary>С этим параметром Vahter запускается сразу к часам, без окна.</summary>
    const string TrayOption = "--tray";

    /// <summary>Каждый раз читает заново: выключить могли и не в Vahter.</summary>
    AutostartState Read();

    /// <returns>false, если Windows не дала это сделать.</returns>
    bool TrySet(bool isOn);
}
