# Нативная часть Vahter: структуры, объявления, права, защита, память

Пометки: **[И]** проверено по источнику, **[З]** замерено на этом ноутбуке, **[П]** предположение, проверить на `Vahter.TestTarget`.
Замеры: сборка 10.0.26300, 16 логических ядер, 444 процесса, 7648 потоков; скрипт на Python, только чтение, чужие процессы не открывались. Код C# ниже не компилировался.
По указанию координатора не раскрыты: проверка подписей (п. 6) и группы процессоров (часть п. 5).

## 1. Снимок: NtQuerySystemInformation, класс 5

Раскладка x64. Поля **[И]** из phnt [1], смещения посчитаны через ctypes, разбор живого снимка сошёлся **[З]**.

`SYSTEM_PROCESS_INFORMATION`, 0x100 байт, сразу за ней `NumberOfThreads` записей потоков:

| Смещ. | Поле | Тип | | Смещ. | Поле | Тип |
|---|---|---|---|---|---|---|
| 0x00 | NextEntryOffset | u32 | | 0x64 | SessionId | u32 |
| 0x04 | NumberOfThreads | u32 | | 0x68 | UniqueProcessKey | ptr |
| 0x08 | WorkingSetPrivateSize | u64 | | 0x70 / 0x78 | PeakVirtualSize / VirtualSize | usize |
| 0x10 | HardFaultCount | u32 | | 0x80 | PageFaultCount | u32 |
| 0x18 | CycleTime | u64 | | 0x88 | PeakWorkingSetSize | usize |
| 0x20 | CreateTime | i64 | | **0x90** | **WorkingSetSize** | usize |
| 0x28 | UserTime | i64 | | 0x98..0xB0 | квоты пулов, 4 поля | usize |
| 0x30 | KernelTime | i64 | | 0xB8 / 0xC0 | PagefileUsage / Peak | usize |
| 0x38 | ImageName | UNICODE_STRING | | **0xC8** | **PrivatePageCount** | usize |
| 0x48 | BasePriority | i32 | | 0xD0, 0xD8, 0xE0 | операции: чтение, запись, прочее | i64 |
| 0x50 | UniqueProcessId | ptr | | 0xE8, 0xF0, 0xF8 | байты: чтение, запись, прочее | i64 |
| 0x58 | InheritedFromUniqueProcessId | ptr | | 0x100 | Threads[] | |
| 0x60 | HandleCount | u32 | | | | |

`SYSTEM_THREAD_INFORMATION`, 0x50 байт: 0x00 KernelTime, 0x08 UserTime, 0x10 CreateTime, 0x18 WaitTime (u32), 0x20 StartAddress, 0x28 ClientId (PID, TID), 0x38 Priority, 0x3C BasePriority, 0x40 ContextSwitches, 0x44 ThreadState, 0x48 WaitReason.

- **Private bytes = `PrivatePageCount`.** Это байты, хотя комментарий phnt говорит о страницах: .NET берёт поле без умножения **[И]** [2]. `PagefileUsage` совпал с ним у всех 444 процессов **[З]**; System Informer берёт `PagefileUsage` **[И]** [3].
- Время в единицах по 100 нс. `CreateTime` побитово равен времени создания из `GetProcessTimes` (проверено на своём процессе **[З]**), поэтому годится для `ProcessKey`.
- Ввод-вывод считает весь I/O, не только диск. В интерфейсе честнее писать «чтение/запись» **[П]**.
- `ImageName.Buffer` указывает внутрь того же буфера: буфер не двигать, строку копировать до следующего снимка.

**Буфер.** Мал: `0xC0000004` и нужный размер в `ReturnLength` (на 4 КБ вернулось 903 256 байт **[З]**). .NET повторяет вызов с запасом 10 КБ и помнит размер **[И]** [2]. Нам: `NativeMemory`, один буфер на всё время, запас 64 КБ. Обычный `byte[]` на 900 КБ попал бы в LOH.

```csharp
internal sealed unsafe class SnapshotBuffer : IDisposable
{
    private byte* _p; private uint _size;

    // Вызывать из одного фонового потока: Span живёт до следующего Query
    public ReadOnlySpan<byte> Query()
    {
        while (true)
        {
            uint needed = 0;
            int status = Nt.NtQuerySystemInformation(5, _p, _size, &needed);
            if (status == Nt.StatusInfoLengthMismatch)
            {
                _size = Math.Max(needed, _size) + 64 * 1024;
                NativeMemory.Free(_p); _p = null;
                _p = (byte*)NativeMemory.Alloc(_size);
                continue;
            }
            if (status < 0) throw new Win32Exception(Nt.RtlNtStatusToDosError(status));
            return new ReadOnlySpan<byte>(_p, (int)needed);
        }
    }
    public void Dispose() { NativeMemory.Free(_p); _p = null; _size = 0; }
}
// Обход: offset += NextEntryOffset, пока он не 0 (последнюю запись тоже обработать).
```

**Заморожен ли процесс.** Правило System Informer **[И]** [3]: `ThreadState == 5` (Waiting) и `WaitReason == 5` (Suspended). Заморожен, если таких потоков больше нуля и вместе с потоками `WrQueue` (15) они составляют все потоки. Часть потоков: «частично».

- `NtSuspendProcess` останавливает только те потоки, что уже есть. Пул потоков Windows пополняет ядро, поэтому таймер или событие заводят в замороженном процессе новый поток, и он работает **[З]** (`TestTarget --pool-wait`). Между делами он стоит в `WrQueue`, и по правилу System Informer процесс выглядел бы полностью замороженным. Vahter такие потоки за приостановленные не считает: иначе повторная заморозка их бы не остановила.
- Новый поток появляется, только если в пуле нет свободного. Свободный застывает вместе с процессом, а Windows рассчитывает на него и ждёт: 27.12.2026 с пустым пулом поток появился в 584 случаях из 584 (до 61 мс), со свободным потоком ни в одном из 48 **[З]**. Общий пул процесса Windows иногда будит сама, поэтому `--pool-wait` ждёт в собственном. Из-за общего, скорее всего, тест изредка и падал: с нарочно разбуженным пулом он падает всегда, а сам по себе случай так и не попался.
- Повторная заморозка держит: 27.12.2026 после неё поток от Windows стоял, а новых за 24 с не появилось, хотя событие подавали ещё трижды **[З]**.
- Разморозил кто-то другой, если не стоит ни один поток, а с записи о заморозке прошло 5 с: запись делается раньше самой заморозки, и снимок между ними пуст. Запись при этом не удалять: поток, занятый в ядре, встаёт позже, и без неё процесс было бы нечем разморозить (`SuspendedProcess.Judge`).
- Без «больше нуля» ошибочно сработает `Secure System`: у него 0 потоков **[З]**. PID 0 и 4 исключить.
- Свёрнутые UWP заморозила сама Windows: `SystemSettings` и `ShellExperienceHost` видны как полностью замороженные **[З]**. Не выдавать это за действие Vahter: сверять со своим списком на диске.
- `explorer.exe` в норме частично заморожен (59 из 202 потоков **[З]**): это не повод для тревоги.
- Отличить заморозку Windows: бит `IsFrozen` (п. 4). Счётчик приостановок и freeze — разные состояния, `NtResumeProcess` не гарантирует, что потоки пойдут **[И]** [4].

**Ловушки дерева [З]:**
- `Registry` и `Secure System` созданы **раньше** своего родителя `System` (на 2,6 с). Правило «родитель старше ребёнка» даст ложное «родитель завершён»: для родителя PID 4 нужно исключение.
- У PID 0 здесь 48 потоков при 16 ядрах: число ядер по нему не определять. Имя PID 0 пустое, подставлять своё.

## 2. Что объявлять вручную

- `NtQuerySystemInformation` и `NtQueryInformationProcess` **есть** в WDK-метаданных [5], а CsWin32 0.3.382 зависит от `Microsoft.Windows.WDK.Win32Metadata` 0.13.25-experimental **[И]** [6]. Смотрел ветку main, генерацию не запускал: пробовать через `NativeMethods.txt` **[П]**.
- `NtSuspendProcess`, `NtResumeProcess` поиском по репозиторию wdkmetadata не найдены **[И]**: объявлять вручную.
- Классы 88 и 61 тем же поиском не найдены, структуры с потоками открыто описаны не полностью. Проще держать четыре функции рядом, с классом типа `int`, как делает .NET [2].

```csharp
internal static unsafe partial class Nt
{
    internal const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
    internal const int StatusInvalidCid        = unchecked((int)0xC000000B); // такого PID нет
    internal const int StatusAccessDenied      = unchecked((int)0xC0000022);

    [LibraryImport("ntdll.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static partial int NtQuerySystemInformation(int cls, void* info, uint length, uint* returned);

    [LibraryImport("ntdll.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static partial int NtQueryInformationProcess(SafeProcessHandle process, int cls, void* info, uint length, uint* returned);

    [LibraryImport("ntdll.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static partial int NtSuspendProcess(SafeProcessHandle process);

    [LibraryImport("ntdll.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static partial int NtResumeProcess(SafeProcessHandle process);

    [LibraryImport("ntdll.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static partial int RtlNtStatusToDosError(int status);
}
```
Нужен `AllowUnsafeBlocks`. Успех: `status >= 0`.

## 3. Путь без открытия процесса: класс 88

Вход и выход `{ nint ProcessId; UNICODE_STRING ImageName }`, 24 байта, буфер строки даёт вызывающий **[И]** [1]. Мал: `0xC0000004`, нужный размер в `MaximumLength`.

- Проверки прав, судя по всему, нет: так написано в System Informer **[И]** [4]. От обычного пользователя вернулись пути 167 из 168 процессов сеанса 0 (кроме PID 0), включая `lsass`, `csrss`, `MsMpEng` **[З]**.
- Цена около 7 мкс на процесс вместе с накладными Python **[З]**. Спрашивать один раз на `ProcessKey`.
- Ответ вида `\Device\HarddiskVolume3\...`. Перевод: `QueryDosDevice` по буквам дисков, сравнение префикса вместе с `\`, кэш таблицы. Не нашли букву: показать как есть.
- Без файла **[З]**: `System` и `Secure System` пусто; `Registry`, `MemCompression`, `vmmem`, `vmmemWSL` дают имя вместо пути. Это не ошибка и не подделка.
- `QueryFullProcessImageName` сразу даёт путь DOS, но требует дескриптор с `PROCESS_QUERY_LIMITED_INFORMATION` **[И]** [7]: для системных процессов обычному пользователю не годится **[П]**.
- PID мог смениться между снимком и запросом: для показа терпимо, для `ProtectionPolicy` путь брать после сверки времени создания.

## 4. Критичность и защита (PPL)

- `IsProcessCritical(handle, out BOOL)`: достаточно `PROCESS_QUERY_LIMITED_INFORMATION` **[И]** [8].
- `NtQueryInformationProcess`, класс **61**, 1 байт `PS_PROTECTION` **[И]** [9]: биты 0–2 тип (0 нет, 1 PPL, 2 PP), бит 3 аудит, биты 4–7 подписант (3 Antimalware, 4 Lsa, 5 Windows, 6 WinTcb, 7 WinSystem). System Informer зовёт его с тем же ограниченным правом **[И]** [3].
- Класс **0** с `PROCESS_EXTENDED_BASIC_INFORMATION`: 64 байта, первым полем записать `Size = 64`, флаги по 0x38: бит 0 защищён, бит 2 завершается, **бит 4 IsFrozen**, бит 7 secure **[И]** [9], не запускал **[П]**.

**PPL сам не мешает заморозке.** Маска запрета для недоминирующего процесса `0xFC7FE`, для Antimalware, Lsa и WinTcb `0xFC7FF`. Остаются разрешены suspend/resume и query-limited, а завершение запрещено только у этих трёх **[И]** [10] (анализ Windows 8.1, на новых сборках не сверено). Вывод: на отказ Windows не рассчитывать, `ProtectionPolicy` обязана сама отказывать и в закрытии, и в заморозке. Для службы с повышенными правами это критично.

**Что получит обычный пользователь при OpenProcess:**

| Цель | Результат |
|---|---|
| PID 0 | `ERROR_INVALID_PARAMETER` **[И]** [11] |
| System, csrss | `ERROR_ACCESS_DENIED` **[И]** [11] |
| прочие процессы SYSTEM, чужой пользователь | обычно `ACCESS_DENIED` даже на query-limited **[П]** |
| свой процесс с повышенными правами | query-limited обычно даётся, terminate, suspend и set отказ (уровень целостности) **[П]** |
| свой обычный процесс | всё нужное **[П]** |

Система сверяет запрошенные права со списком доступа процесса; `SeDebugPrivilege` обходит эту сверку **[И]** [11]. Решение: не открылся или запрос не удался, значит отказ, но с текстом «Нет прав узнать, что это за процесс», а не «критический».

## 5. Минимальные права

| Действие | Право | Источник |
|---|---|---|
| TerminateProcess | `PROCESS_TERMINATE` 0x0001 | **[И]** [12] |
| NtSuspendProcess / NtResumeProcess | `PROCESS_SUSPEND_RESUME` 0x0800 | **[И]** [4] |
| SetPriorityClass, SetProcessAffinityMask, SetProcessInformation (EcoQoS) | `PROCESS_SET_INFORMATION` 0x0200 | **[И]** [12] |
| критичность, защита, время создания, путь | `PROCESS_QUERY_LIMITED_INFORMATION` 0x1000 | **[И]** [8] [4] |
| ожидание завершения | `SYNCHRONIZE` 0x00100000 | **[И]** [12] |

- Порядок `OpenVerified`: открыть с `право | 0x1000`, сравнить `GetProcessTimes` с `ProcessKey`, проверить политику, действовать **тем же** дескриптором. Пока он открыт, PID не переиспользуют **[П]**.
- `TerminateProcess` асинхронен: «закрыт» писать после ожидания дескриптора. Для уже завершённого вернёт `ERROR_ACCESS_DENIED` **[И]** [12]: сначала проверить ожиданием 0 мс, иначе выйдет ложное «нет прав».
- EcoQoS: `ControlMask = StateMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED`; вернуть решение системе: обе маски 0 **[И]** [13]. Режим дочерним процессам не достаётся, читать его можно с правом 0x1000, проверено 28.12.2026. Что он даёт: `rules.md`, раздел 8. Маска ядер наследуется дочерними процессами **[И]** [14].

## 6. Память системы

`GetPerformanceInfo` (psapi): `CommitTotal`, `CommitLimit`, `PhysicalAvailable`, `PhysicalTotal` в **страницах**, умножать на `PageSize` **[И]** [15].

- `GlobalMemoryStatusEx` для предела не годится: `ullTotalPageFile` это меньшее из пределов системы и текущего процесса, документация сама отсылает к `GetPerformanceInfo` **[И]** [16].
- `CommitLimit` мягкий, если файл подкачки может расти **[И]** [15]: предупреждать по доле `CommitTotal / CommitLimit` и отдельно по `PhysicalAvailable`. Пороги подобрать **[П]**.
- `Memory Compression` держал 1,9 ГБ рабочего набора **[З]**: в списке виновников не показывать, это сжатая память других программ **[П]**.

## 7. Процессор и цена обновления

- Доля = Δ(User+Kernel) процесса / Δ(User+Kernel) системы из `GetSystemTimes`, где Kernel **уже включает простой** **[И]** [17]. Число ядер отдельно не нужно (до 64 ядер). PID 0 показывать как простой и не суммировать.
- System Informer по умолчанию считает по `CycleTime` **[И]** [3]. Для P/E-ядер цифры двух способов разойдутся **[П]**; начать со времени.
- Класс 5: медиана 7,8 мс, 0,9 МБ **[З]**. Раз в секунду это 0,8% одного ядра, или 0,05% всего процессора. Разбор в C# и WPF не измерены, вероятно, дороже будут они **[П]**.
- Класс 252 (`SystemBasicProcessInformation`): 0,07 мс **[З]**, официально с 26100.4770 **[И]** [18], но без процессора и памяти. Годится для частой проверки новых процессов. Класс 148 обычному пользователю отказал **[З]**.

## Источники

phnt и System Informer: ветка master, коммит f5d1f392 (`https://github.com/winsiderss/systeminformer/blob/master/` + путь). Документация: `https://learn.microsoft.com/windows/win32/` + путь.

- [1] phnt/include/ntexapi.h, ntkeapi.h; [2] https://github.com/dotnet/runtime/blob/main/src/libraries/System.Diagnostics.Process/src/System/Diagnostics/ProcessManager.Windows.cs; [3] SystemInformer/procprv.c
- [4] phlib/nativeprocess.c; phnt/include/ntpsapi.h (комментарии к NtSuspendProcess, NtResumeProcess); [5] https://github.com/microsoft/wdkmetadata/blob/main/generation/WDK/manual/Nt.cs; [6] https://api.nuget.org/v3-flatcontainer/microsoft.windows.cswin32/0.3.382/microsoft.windows.cswin32.nuspec
- [7] api/winbase/nf-winbase-queryfullprocessimagenamew; [8] api/processthreadsapi/nf-processthreadsapi-isprocesscritical; [9] phnt/include/ntpsapi.h (PS_PROTECTION, PROCESS_EXTENDED_BASIC_INFORMATION)
- [10] https://www.alex-ionescu.com/?p=116; [11] api/processthreadsapi/nf-processthreadsapi-openprocess; [12] procthread/process-security-and-access-rights; api/processthreadsapi/nf-processthreadsapi-terminateprocess, -setpriorityclass
- [13] api/processthreadsapi/nf-processthreadsapi-setprocessinformation; [14] api/winbase/nf-winbase-setprocessaffinitymask; [15] api/psapi/ns-psapi-performance_information
- [16] api/sysinfoapi/ns-sysinfoapi-memorystatusex; [17] api/processthreadsapi/nf-processthreadsapi-getsystemtimes; [18] api/winternl/nf-winternl-ntquerysysteminformation
