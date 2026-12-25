# Этап 2 «Служба и история»: выводы и проект

Исследование прервано на середине из-за лимита. Пометки:
- **[П]** проверено: по исходникам или документации, либо опытом на этой машине (Windows 11, без прав администратора, только свои процессы).
- **[Н]** не проверено: предположение или знание по памяти. Проверить до кода.

Фрагменты C# не компилировались. Пробы не сохранены.

## 1. Именованный канал

Опыт с каналом внутри одного процесса [П]:

| Что пробовали | Итог |
|---|---|
| Второй экземпляр канала тем же пользователем без права `CreateNewInstance` | ошибка 5 |
| Чужой сервер с `FIRST_PIPE_INSTANCE` на занятое имя | ошибка 5 |
| Клиент с `GENERIC_READ\|GENERIC_WRITE` при ACE `0x12019B` (ReadWrite + Synchronize) | подключился |
| Подключение через `\\127.0.0.1\pipe\...`, в DACL только запрет `NETWORK` | **подключился**, PID клиента подменён на 65279 |
| То же с флагом `PIPE_REJECT_REMOTE_CLIENTS` | ошибка 5 |
| Обычный пользователь ставит каналу владельца SYSTEM или Administrators | ошибка 1307 |
| Клиент без явного уровня олицетворения | сервер получил полный `Impersonation` |

Решения:
1. **Одного запрета NETWORK мало, нужен `PIPE_REJECT_REMOTE_CLIENTS`.** .NET 10 этот флаг не ставит и задать не даёт [П, `NamedPipeServerStream.Windows.cs`]. Создавать канал через CsWin32 `CreateNamedPipe` и оборачивать дескриптор в `NamedPipeServerStream(direction, isAsync, isConnected: false, handle)`. Что `WaitForConnectionAsync` работает на такой обёртке: [Н].
2. DACL: `D:P(D;;FA;;;NU)(A;;0x12019b;;;<SID пользователя>)(A;;FA;;;SY)`, владелец SYSTEM. Право `CreateNewInstance` пользователю не давать, иначе он поднимет свой экземпляр [П, документация и опыт].
3. `PipeOptions.CurrentUserOnly` не подходит: служба и приложение работают под разными пользователями, а вместе с `PipeSecurity` .NET 10 бросает `ArgumentException` [П].
4. Первый экземпляр создавать с `FILE_FLAG_FIRST_PIPE_INSTANCE`. Имя занято: служба пишет в журнал событий и не работает, а не подключается к чужому каналу.
5. **Клиент проверяет сервер** до отправки данных: владелец канала SYSTEM (подделать без прав администратора нельзя [П]); PID из `GetNamedPipeServerProcessId` совпадает с PID службы «Vahter» из `QueryServiceStatusEx` [Н]. Путь и подпись вторичны: открыть процесс SYSTEM обычному пользователю, скорее всего, не дадут [Н].
6. Клиент подключается с `TokenImpersonationLevel.Identification`. Умолчание .NET (`None`) не ставит SQOS, и сервер может действовать от имени клиента [П].
7. **Сервер проверяет клиента**: сначала прочитать первый кадр, затем `RunAsClient` и сравнить SID. До чтения олицетворение может вернуть 1368 [П]. PID клиента ненадёжен: его подделывают через SMB, передачу дескриптора и повтор PID [П, Project Zero, 2019]. Использовать его только для журнала и как слабый фильтр.

```csharp
// эскиз: 0x8 = PIPE_REJECT_REMOTE_CLIENTS, в PipeOptions его нет
var handle = PInvoke.CreateNamedPipe(@"\\.\pipe\Vahter.v1",
    PIPE_ACCESS_DUPLEX | FILE_FLAG_OVERLAPPED | (first ? FILE_FLAG_FIRST_PIPE_INSTANCE : 0),
    PIPE_TYPE_BYTE | PIPE_REJECT_REMOTE_CLIENTS, MaxClients, 65536, 4096, 0, securityAttributes);
var pipe = new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, handle);
```

**Кому разрешено.** SID записывает установщик в место, доступное на запись только администраторам. SID передаёт приложение явно: при вводе чужого пароля в UAC повышенный процесс работает от имени другого пользователя. Место хранения (реестр или файл) согласовать с хозяином.

**Другой процесс того же пользователя.** Полностью отсечь нельзя: он может внедриться в приложение или взять его дескриптор. Чем ограничить:
- То, что пользователь может сам, приложение делает само, без службы. Службе остаётся только недоступное ему.
- Действия над процессами с повышенными правами по умолчанию выключены. Включаются один раз через UAC, настройка лежит под правами администратора.
- `ProtectionPolicy` в службе, ограничение частоты, запись каждого действия и видимое уведомление.
- Путь клиента внутри `Program Files\Vahter`: помеха, а не граница.

## 2. Протокол

- Кадр: 4 байта длины (little-endian) и JSON UTF-8 с source generation. Живой снимок по каналу не идёт, поэтому двоичный формат не нужен.
- Запрос до 4 КБ, ответ до 1 МБ. Длину проверять **до** выделения памяти. Глубина JSON до 8, неизвестные поля отклонять. Готовый строгий режим `JsonSerializerOptions.Strict` в .NET 10: [Н].
- Первый кадр `Hello` с версией. Не совпала: отказ с понятным текстом.
- Тайм-ауты: 2 с на `Hello`, 5 с на недочитанный кадр, 5 мин простоя. До 4 подключений. Действия: 5 в секунду, всплеск 20; чтение: 20 в секунду. Числа предварительные [Н].
- Команды: `Hello`, `GetStatus`, `GetTopConsumers`, `GetProcessHistory`, `GetActions`, `GetMemoryEvents`, `Kill`, `KillTree`, `Suspend`, `Resume`, `SetPriority`, `SetAffinity`. Строк для запуска, путей и SQL в запросах нет.
- Каждое действие несёт `ProcessKey`. Служба сама открывает процесс, сверяет время создания и заново вызывает `ProtectionPolicy`. Для `KillTree` дерево строит служба, список от клиента не принимается.

```csharp
[JsonPolymorphic(TypeDiscriminatorPropertyName = "cmd")]
[JsonDerivedType(typeof(HelloRequest), "hello")]
[JsonDerivedType(typeof(KillRequest), "kill")] // и далее весь закрытый список
public abstract record ServiceRequest(int Id);
public sealed record KillRequest(int Id, ProcessKey Key) : ServiceRequest(Id);
```

## 3. ETW

Выбор: провайдер `Microsoft-Windows-Kernel-Process`, ключ `0x10`, уровень 4, свой сеанс `Vahter-Process`. Причина: в нём есть `CreateTime`, то есть сразу `ProcessKey`. Манифест прочитан на этой машине [П]:
- `ProcessStart` (1), версии 0-4: PID, CreateTime, ParentProcessID, SessionID, ImageName; с версии 3 ещё ProcessSequenceNumber и сведения о повышении прав.
- `ProcessStop` (2), версии 0-2: CreateTime, ExitTime, ExitCode, CommitPeak; с версии 1 ещё CPUCycleCount и объёмы чтения и записи. Это даёт расход даже для процессов короче секунды.
- `ProcessRundown` (15) есть. Что его вызывает `CaptureState`: [Н].
- Командной строки в событиях нет.

Права: администраторы, группа Performance Log Users, службы LocalSystem, LocalService, NetworkService [П]. Без прав ETW недоступен, запасной путь: разница снимков раз в секунду, короткие процессы теряются.

По исходникам TraceEvent (ветка main, не метка 4.0.2) [П]:
- Конструктор по умолчанию закрывает и заново открывает сеанс с тем же именем: постоянное имя решает зависший после сбоя сеанс. При удалении службы сеанс остановить отдельно.
- Буфер по умолчанию не меньше **64 МБ**. Для этих событий задать `BufferSizeMB` около 4 [Н, проверить потери].
- `EventsLost` даёт число потерь. Выросло: записать пробел в историю и сделать новый снимок.
- `FILETIME` превращается в местный `DateTime`. Надёжнее читать байты самим, такой разбор ещё и тестируется без прав.

Пределы: 8 сеансов на провайдера [П], 64 на систему по умолчанию [П]. Не хватило: перейти на снимки и показать это в статусе.
Порядок запуска: включить сеанс, потом взять снимок, потом слить по `ProcessKey`. Точное совпадение `CreateTime` из ETW и `NtQuerySystemInformation`: [Н], нужен запуск с правами.

```csharp
// смещения выведены из манифеста, на живом событии не проверены
static ProcessKey ReadKey(int eventId, int version, ReadOnlySpan<byte> d)
{
    bool hasSequence = eventId == 2 ? version >= 2 : version >= 3; // только события 1 и 2
    int pid = BinaryPrimitives.ReadInt32LittleEndian(d);
    long created = BinaryPrimitives.ReadInt64LittleEndian(d[(hasSequence ? 12 : 4)..]);
    return new ProcessKey(pid, created);
}
```

## 4. История в SQLite

Замеры [П], Python и SQLite 3.50.4, не `Microsoft.Data.Sqlite`; в .NET перемерить:

| План | Строк в пачке | Запись, медиана | Байт на строку |
|---|---|---|---|
| 450 процессов, шаг 1 с, пачка раз в 1 с | 450 | 2,4 мс | 37,6 |
| 450 процессов, шаг 1 с, пачка раз в 60 с | 27 000 | 113 мс | 37,5 |
| 70 активных, шаг 5 с, пачка раз в 60 с | 840 | 3,9 мс | 36,7 |
| 200 процессов, шаг 1 мин | 200 | 0,9 мс | 37,1 |

- Ключ `(t, p)`, а не `(p, t)`: пачка в 27 000 строк пишется 113 мс вместо 1052 мс.
- Всё подряд раз в секунду дало бы около 61 МБ в час (расчёт), поэтому писать только активных. Один замер здесь: из 487 процессов за 5 с заметно работали 68 (процессор от 50 мс, память от 1 МБ или диск от 64 КБ).
- Секунды держать в памяти за последние 10-15 минут. На диск: 5 с на 24 часа, минуты на 7 дней, часы на 180 дней. Расчёт: около 45 + 75 + 32 = 150 МБ. Предел файла 256 МБ через `max_page_count`, при приближении удалять старое.
- `auto_vacuum=INCREMENTAL` (до создания таблиц), `journal_mode=WAL`, `synchronous=NORMAL`, `cache_size=-1024`. Пишет один поток, одна пачка в минуту. Действия и события памяти записывать сразу.

```sql
CREATE TABLE process(id INTEGER PRIMARY KEY, pid INTEGER NOT NULL, created INTEGER NOT NULL,
  parent_pid INTEGER, parent_created INTEGER, name TEXT NOT NULL, path TEXT,
  exited INTEGER, exit_code INTEGER, UNIQUE(pid, created)) STRICT;
CREATE TABLE sample_5s(t INTEGER NOT NULL, p INTEGER NOT NULL, cpu INTEGER, cpu_max INTEGER,
  private_kb INTEGER, ws_kb INTEGER, read_kb INTEGER, write_kb INTEGER, n INTEGER,
  PRIMARY KEY(t, p)) STRICT, WITHOUT ROWID; -- sample_1m и sample_1h такие же
CREATE TABLE action(id INTEGER PRIMARY KEY, t INTEGER NOT NULL, kind TEXT NOT NULL, p INTEGER,
  source TEXT NOT NULL, outcome TEXT NOT NULL, reason TEXT) STRICT;
CREATE TABLE memory_event(id INTEGER PRIMARY KEY, t INTEGER NOT NULL, free_ram_kb INTEGER,
  commit_kb INTEGER, commit_limit_kb INTEGER, culprits TEXT) STRICT;
CREATE TABLE gap(t_from INTEGER NOT NULL, t_to INTEGER NOT NULL, reason TEXT NOT NULL) STRICT;
```

- Миграции: `PRAGMA user_version`, каждый шаг в транзакции. Версия файла новее программы: не открывать и сказать об этом.
- Файл приложения: `%LOCALAPPDATA%\Vahter\history.db`. Файл службы: `%ProgramData%\Vahter`, запись только SYSTEM и администраторам. Приложение читает его через канал, не напрямую.
- Папку в ProgramData пользователь может создать заранее [Н], поэтому служба проверяет владельца и отсутствие ссылки. Базу пользователя служба не открывает.
- Пакеты [П]: `Microsoft.Data.Sqlite` 10.0.16 тянет SQLitePCLRaw 2.1.14, вне известной уязвимости (до 2.1.11). TraceEvent 4.0.2 тянет `System.Text.Json` 10.0.3 с уязвимостью (10.0.0-10.0.15). SDK 10 должен убрать его сам, но проверить: иначе `-warnaserror` сломает сборку. Установлена среда 10.0.16, где это исправлено.
- `Microsoft.Extensions.Hosting.WindowsServices` 10.0.16 существует [П]. Это новый пакет: спросить хозяина.

## 5. Что проверяется без установки и прав

**Можно:** история и прореживание на временном файле; миграции; кадры, пределы, версия, частота; канал внутри теста с DACL на своего пользователя, занятое имя, отказ через `\\127.0.0.1`; разбор событий ETW на собранных байтах; источник событий по разнице снимков; служба в консольном режиме [Н]; действия на `Vahter.TestTarget`.
**Нельзя:** живой сеанс ETW, потери и зависший сеанс; владелец SYSTEM и проверка через диспетчер служб; действия над чужими повышенными процессами; права на ProgramData; установка, обновление, удаление. На это нужно согласие хозяина.

## 6. Задачи (файлы не пересекаются)

Сначала один человек кладёт контракты в `Core`, остальные их не меняют.

| № | Задача | Файлы |
|---|---|---|
| 1 | Контракты и протокол: запросы, ответы, кадр, пределы | `Core/Ipc/`, `Core/History/` (только интерфейсы) |
| 2 | Хранилище: схема, миграции, пачки, прореживание, предел | проект для SQLite согласовать |
| 3 | Канал: создание, проверка сторон, частота | `Native/Pipes/` |
| 4 | События: ETW, разбор, разница снимков | `Native/Events/` |
| 5 | Служба: хост, обработчик команд, политика, журнал | `Service/` |
| 6 | Приложение: графики «кто и когда грузил», статус службы | `App/History/` |

```csharp
public interface IProcessEventSource : IAsyncDisposable
{ IAsyncEnumerable<ProcessEvent> ReadAllAsync(CancellationToken ct); long LostEvents { get; } }
public interface IHistoryWriter
{ void Enqueue(SampleBatch batch); Task RecordActionAsync(ActionEntry entry, CancellationToken ct); }
public interface IHistoryReader
{ Task<IReadOnlyList<ConsumerRow>> GetTopAsync(TimeRange range, int limit, CancellationToken ct); }
public interface IServiceClient
{ Task<ServiceResponse> SendAsync(ServiceRequest request, CancellationToken ct); }
```

Порядок: 1, затем 2, 3, 4 параллельно, затем 5 и 6. Историю от лица приложения (1, 2, 6 и источник по снимкам) можно выпустить без службы.
