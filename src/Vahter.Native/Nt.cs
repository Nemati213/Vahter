using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Vahter.Native;

/// <summary>Функции ntdll, которых нет в CsWin32 или которые он описывает не полностью.</summary>
internal static unsafe partial class Nt
{
    public const int SystemProcessInformationClass = 5;
    public const int SystemProcessIdInformationClass = 88;
    public const int ProcessProtectionInformationClass = 61;

    public const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
    public const int StatusInvalidCid = unchecked((int)0xC000000B);
    public const int StatusAccessDenied = unchecked((int)0xC0000022);
    public const int StatusProcessIsTerminating = unchecked((int)0xC000010A);

    [LibraryImport("ntdll.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial int NtQuerySystemInformation(int infoClass, void* info, uint length, uint* returned);

    [LibraryImport("ntdll.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial int NtQueryInformationProcess(
        SafeProcessHandle process, int infoClass, void* info, uint length, uint* returned);

    // Не TerminateProcess: тот для уже завершённого отвечает «нет прав», и причину не различить
    [LibraryImport("ntdll.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial int NtTerminateProcess(SafeProcessHandle process, int exitStatus);

    [LibraryImport("ntdll.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial int NtSuspendProcess(SafeProcessHandle process);

    [LibraryImport("ntdll.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial int NtResumeProcess(SafeProcessHandle process);

    [LibraryImport("ntdll.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial int RtlNtStatusToDosError(int status);
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct UnicodeString
{
    /// <summary>Длина в байтах.</summary>
    public ushort Length;
    public ushort MaximumLength;
    public char* Buffer;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SystemProcessIdInformation
{
    public nint ProcessId;
    public UnicodeString ImageName;
}

/// <summary>Запись SYSTEM_PROCESS_INFORMATION на x64, только нужные поля. Сразу за ней идут потоки.</summary>
[StructLayout(LayoutKind.Explicit, Size = 0x100)]
internal struct SystemProcessInformation
{
    [FieldOffset(0x00)] public uint NextEntryOffset;
    [FieldOffset(0x04)] public uint NumberOfThreads;
    [FieldOffset(0x20)] public long CreateTime;
    [FieldOffset(0x28)] public long UserTime;
    [FieldOffset(0x30)] public long KernelTime;
    [FieldOffset(0x38)] public UnicodeString ImageName;
    [FieldOffset(0x50)] public nint UniqueProcessId;
    [FieldOffset(0x58)] public nint InheritedFromUniqueProcessId;
    [FieldOffset(0x60)] public uint HandleCount;
    [FieldOffset(0x64)] public uint SessionId;
    [FieldOffset(0x90)] public nint WorkingSetSize;

    /// <summary>Вопреки имени это байты, а не страницы.</summary>
    [FieldOffset(0xC8)] public nint PrivatePageCount;
    [FieldOffset(0xE8)] public long ReadTransferCount;
    [FieldOffset(0xF0)] public long WriteTransferCount;
}

/// <summary>Запись SYSTEM_THREAD_INFORMATION на x64, только нужные поля.</summary>
[StructLayout(LayoutKind.Explicit, Size = 0x50)]
internal struct SystemThreadInformation
{
    public const uint StateWaiting = 5;
    public const uint WaitReasonSuspended = 5;

    [FieldOffset(0x44)] public uint ThreadState;
    [FieldOffset(0x48)] public uint WaitReason;
}
