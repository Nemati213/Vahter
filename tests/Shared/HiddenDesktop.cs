using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Vahter.Tests.Shared;

/// <summary>
/// Свой рабочий стол Windows для окна теста. На общем столе окно иногда выходило на передний план: клавиши человека
/// попадали в него, а щелчок по другому окну забирал фокус, и тест падал. Сюда ввод человека не доходит.
/// </summary>
internal sealed class HiddenDesktop : IDisposable
{
    private const uint GenericAll = 0x10000000;
    private const uint ApartmentThreaded = 2;

    private readonly nint _handle;

    public HiddenDesktop()
    {
        _handle = CreateDesktop($"Vahter.Tests.{Guid.NewGuid():N}", 0, 0, 0, GenericAll, 0);
        if (_handle == 0)
            throw new Win32Exception();
    }

    /// <summary>Перевести сюда текущий поток STA. Звать, пока он не создал ни одного окна.</summary>
    public void Enter()
    {
        // У потока STA уже есть скрытое окно COM, а с окном стол не сменить: COM закрываем и открываем заново
        CoUninitialize();
        if (!SetThreadDesktop(_handle))
            throw new Win32Exception();
        Marshal.ThrowExceptionForHR(CoInitializeEx(0, ApartmentThreaded));
    }

    public void Dispose() => CloseDesktop(_handle);

    [DllImport("user32.dll", EntryPoint = "CreateDesktopW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint CreateDesktop(string name, nint device, nint mode, uint flags, uint access, nint security);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetThreadDesktop(nint desktop);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseDesktop(nint desktop);

    [DllImport("ole32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void CoUninitialize();

    [DllImport("ole32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CoInitializeEx(nint reserved, uint mode);
}
