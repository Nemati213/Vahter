using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Vahter.Core.Processes;

namespace Vahter.Native;

/// <summary>Кто мы сами. Нужен, чтобы «Вахтер» не принял себя за чужого.</summary>
public static class CurrentProcessKey
{
    private static readonly ProcessKey Key = Read();

    public static ProcessKey Get() => Key;

    private static ProcessKey Read()
    {
        // Псевдодескриптор текущего процесса, закрывать его не надо
        using var self = new SafeProcessHandle(-1, ownsHandle: false);
        return ProcessHandles.TryReadTimes(self, out var created, out _)
            ? new ProcessKey(Environment.ProcessId, created)
            : throw new Win32Exception(Marshal.GetLastPInvokeError());
    }
}
