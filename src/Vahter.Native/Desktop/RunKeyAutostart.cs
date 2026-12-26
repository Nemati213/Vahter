using System.Security;
using Microsoft.Win32;
using Vahter.Core.Desktop;

namespace Vahter.Native.Desktop;

/// <summary>
/// Автозагрузка через раздел Run текущего пользователя: прав администратора не нужно, а в «Диспетчере задач» её видно и
/// можно выключить. Решение Windows здесь только читается: отменять то, что человек выключил там, нельзя.
/// </summary>
public sealed class RunKeyAutostart : IAutostart
{
    internal const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    internal const string ValueName = "Vahter";

    private readonly RegistryKey _user;
    private readonly string _command;

    /// <param name="exePath">Что запускать.</param>
    public RunKeyAutostart(string exePath)
        : this(Registry.CurrentUser, exePath)
    {
    }

    internal RunKeyAutostart(RegistryKey user, string exePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exePath);
        _user = user;
        _command = $"\"{exePath}\" {IAutostart.TrayOption}";
    }

    public AutostartState Read()
    {
        try
        {
            using var run = _user.OpenSubKey(RunKey);
            if (run?.GetValue(ValueName) is not string command)
                return AutostartState.Off;
            if (!command.Equals(_command, StringComparison.OrdinalIgnoreCase))
                return AutostartState.AnotherCopy;

            // Нечётный первый байт: выключено человеком. Записи нет: в Windows этого не трогали
            using var approved = _user.OpenSubKey(ApprovedKey);
            return approved?.GetValue(ValueName) is byte[] { Length: > 0 } flags && (flags[0] & 1) != 0
                ? AutostartState.BlockedInWindows
                : AutostartState.On;
        }
        catch (Exception error) when (IsRefusal(error))
        {
            return AutostartState.Off;
        }
    }

    public bool TrySet(bool isOn)
    {
        try
        {
            using var run = _user.CreateSubKey(RunKey);
            if (isOn)
                run.SetValue(ValueName, _command, RegistryValueKind.String);
            else
                run.DeleteValue(ValueName, throwOnMissingValue: false);
            return true;
        }
        catch (Exception error) when (IsRefusal(error))
        {
            return false;
        }
    }

    private static bool IsRefusal(Exception error) => error is IOException or UnauthorizedAccessException or SecurityException;
}
