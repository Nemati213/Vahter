using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using Vahter.Core.Ipc;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.Storage.FileSystem;
using Windows.Win32.System.Pipes;

namespace Vahter.Native.Pipes;

/// <summary>
/// Открывает обе стороны канала напрямую через Windows: запретить подключения по сети и задать владельца .NET не даёт.
/// </summary>
internal static class PipeHandles
{
    // Чтение и запись без права создавать экземпляры: иначе приложение могло бы поднять свой канал рядом со службой
    private const uint ClientRights = 0x12019b;

    // Подсказка для Windows, а не предел: длинный ответ уйдёт частями
    private const uint OutBufferBytes = 64 * 1024;

    private static string PathOf(string name) => @"\\.\pipe\" + name;

    /// <summary>Кому что можно. Сеть отсекается ещё и здесь, владелец назван явно: по нему клиент узнаёт службу.</summary>
    public static string DescribeAccess(SecurityIdentifier server, SecurityIdentifier user) =>
        $"O:{server}D:P(D;;FA;;;NU)(A;;0x{ClientRights:x};;;{user})(A;;FA;;;{server})";

    /// <param name="name">Имя канала.</param>
    /// <param name="access">Права, SDDL.</param>
    /// <param name="first">Имя должно быть свободно. Без этого Windows молча добавила бы экземпляр к чужому каналу.</param>
    /// <exception cref="IOException">Канал не создан. Чаще всего имя уже занято.</exception>
    public static unsafe NamedPipeServerStream CreateServer(string name, string access, bool first)
    {
        var descriptor = new RawSecurityDescriptor(access);
        var bytes = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(bytes, 0);

        var openMode = FILE_FLAGS_AND_ATTRIBUTES.PIPE_ACCESS_DUPLEX | FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_OVERLAPPED;
        if (first)
            openMode |= FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_FIRST_PIPE_INSTANCE;

        fixed (byte* security = bytes)
        fixed (char* path = PathOf(name))
        {
            var attributes = new SECURITY_ATTRIBUTES
            {
                nLength = (uint)sizeof(SECURITY_ATTRIBUTES),
                lpSecurityDescriptor = security,
            };
            var handle = new SafePipeHandle(PInvoke.CreateNamedPipe(
                path,
                openMode,
                NAMED_PIPE_MODE.PIPE_TYPE_BYTE | NAMED_PIPE_MODE.PIPE_REJECT_REMOTE_CLIENTS,
                IpcProtocol.MaxClients,
                OutBufferBytes,
                IpcProtocol.MaxRequestBytes,
                0,
                &attributes), ownsHandle: true);
            if (handle.IsInvalid)
            {
                // Не GetLastPInvokeError: CsWin32 объявляет эту функцию без SetLastError, и там был бы ноль
                var error = new Win32Exception(Marshal.GetLastSystemError());
                throw new IOException($"Канал {name} не создан: {error.Message}", error);
            }

            return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, handle);
        }
    }

    /// <summary>null, если не вышло: канала нет, все подключения заняты или нас не пускают.</summary>
    public static unsafe NamedPipeClientStream? TryOpenClient(string name, out WIN32_ERROR error)
    {
        fixed (char* path = PathOf(name))
        {
            // Серверу видно, кто пришёл, но действовать от нашего имени он не может: канал ещё может оказаться чужим
            var handle = new SafePipeHandle(PInvoke.CreateFile(
                path,
                ClientRights,
                FILE_SHARE_MODE.FILE_SHARE_NONE,
                null,
                FILE_CREATION_DISPOSITION.OPEN_EXISTING,
                FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_OVERLAPPED
                    | FILE_FLAGS_AND_ATTRIBUTES.SECURITY_SQOS_PRESENT
                    | FILE_FLAGS_AND_ATTRIBUTES.SECURITY_IDENTIFICATION,
                default), ownsHandle: true);
            if (handle.IsInvalid)
            {
                error = (WIN32_ERROR)Marshal.GetLastPInvokeError();
                return null;
            }

            error = WIN32_ERROR.ERROR_SUCCESS;
            return new NamedPipeClientStream(PipeDirection.InOut, isAsync: true, isConnected: true, handle);
        }
    }

    /// <summary>Другая сторона на месте и ничего не прислала. Спрашивать, когда ответа не ждём.</summary>
    public static unsafe bool IsQuiet(PipeStream pipe)
    {
        uint waiting;
        return PInvoke.PeekNamedPipe((HANDLE)pipe.SafePipeHandle.DangerousGetHandle(), null, 0, null, &waiting, null) && waiting == 0;
    }
}
