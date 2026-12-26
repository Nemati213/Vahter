using System.IO.Pipes;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using Vahter.Core.Ipc;
using Windows.Win32;
using Windows.Win32.Security;

namespace Vahter.Native.Pipes;

/// <summary>Узнаёт, кто на другом конце канала, по маркеру доступа, с которым он открыл канал.</summary>
internal static class PipeCaller
{
    /// <summary>Спрашивать после первого чтения: до него Windows может ещё не знать клиента.</summary>
    /// <returns>null, если Windows не сказала. Верить такому клиенту нельзя.</returns>
    public static unsafe ServiceCaller? Of(NamedPipeServerStream pipe)
    {
        using var token = OpenToken(pipe.SafePipeHandle);
        if (token is null)
            return null;

        // Сам SID ложится в этот же буфер, структура только указывает на него
        var size = (uint)(sizeof(TOKEN_USER) + SecurityIdentifier.MaxBinaryLength);
        var user = stackalloc byte[(int)size];
        int session;
        if (!PInvoke.GetTokenInformation(token, TOKEN_INFORMATION_CLASS.TokenUser, user, size, out _)
            || !PInvoke.GetTokenInformation(token, TOKEN_INFORMATION_CLASS.TokenSessionId, &session, sizeof(int), out _))
        {
            return null;
        }

        return new ServiceCaller(new SecurityIdentifier((nint)((TOKEN_USER*)user)->User.Sid.Value).Value, session);
    }

    private static SafeFileHandle? OpenToken(SafePipeHandle pipe)
    {
        // Вхолостую: первый вызов готовит сам себя, и под чужими правами это могло бы не выйти
        PInvoke.RevertToSelf();
        if (!PInvoke.ImpersonateNamedPipeClient(pipe))
            return null;

        SafeFileHandle token;
        bool opened;
        try
        {
            // Своими правами: чужих хватает только на то, чтобы узнать имя
            opened = PInvoke.OpenThreadToken(PInvoke.GetCurrentThread_SafeHandle(), TOKEN_ACCESS_MASK.TOKEN_QUERY, true, out token);
        }
        finally
        {
            // Поток вернётся в общий пул, и чужая работа не должна пойти от имени клиента
            if (!PInvoke.RevertToSelf())
                Environment.FailFast("Поток службы остался с правами клиента");
        }

        if (opened)
            return token;

        token.Dispose();
        return null;
    }
}
