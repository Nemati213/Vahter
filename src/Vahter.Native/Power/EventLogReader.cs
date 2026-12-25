using System.Buffers;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.EventLog;

namespace Vahter.Native.Power;

/// <summary>Читает записи журнала Windows по порядку и помнит, на какой остановился.</summary>
internal sealed class EventLogReader : IDisposable
{
    // Записи о сне весят один-два килобайта
    private const int InitialChars = 4096;
    private const uint TimeoutMilliseconds = 10_000;

    private readonly string _log;
    private readonly string _query;
    private SafeHandle? _bookmark;

    /// <param name="log">Имя журнала.</param>
    /// <param name="query">Какие записи нужны, XPath.</param>
    /// <param name="bookmarkXml">С какой записи продолжить. null: с самой старой.</param>
    public EventLogReader(string log, string query, string? bookmarkXml = null)
    {
        _log = log;
        _query = query;
        if (bookmarkXml is not null)
            _bookmark = Checked(PInvoke.EvtCreateBookmark(bookmarkXml));
    }

    /// <summary>Записи после прошлого чтения, каждая в виде XML.</summary>
    /// <remarks>
    /// Запись с закладкой могла исчезнуть: журнал очистили или он заполнился. Тогда отдаёт весь журнал заново.
    /// </remarks>
    /// <exception cref="Win32Exception">Журнал не прочитался. Следующий вызов продолжит с того же места.</exception>
    public IEnumerable<string> ReadNew()
    {
        using var results = Checked(PInvoke.EvtQuery(
            null, _log, _query, (uint)(EVT_QUERY_FLAGS.EvtQueryChannelPath | EVT_QUERY_FLAGS.EvtQueryForwardDirection)));

        // Встать можно только на саму закладку, поэтому первую запись надо пропустить
        var skip = _bookmark is not null
            && PInvoke.EvtSeek(results, 0, _bookmark, (uint)(EVT_SEEK_FLAGS.EvtSeekRelativeToBookmark | EVT_SEEK_FLAGS.EvtSeekStrict));
        if (_bookmark is not null && !skip && !PInvoke.EvtSeek(results, 0, null, (uint)EVT_SEEK_FLAGS.EvtSeekRelativeToFirst))
        {
            // В журнале нет ни одной подходящей записи
            yield break;
        }

        while (Next(results) is { } record)
        {
            using (record)
            {
                if (skip)
                {
                    skip = false;
                    continue;
                }

                yield return ToXml(record);

                // Только теперь: запись, на которой чтение сорвалось, придёт ещё раз
                _bookmark ??= Checked(PInvoke.EvtCreateBookmark(null));
                if (!PInvoke.EvtUpdateBookmark(_bookmark, record))
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
        }
    }

    public void Dispose() => _bookmark?.Dispose();

    private static EvtCloseSafeHandle? Next(SafeHandle results)
    {
        Span<nint> records = stackalloc nint[1];
        uint returned = 0;
        if (PInvoke.EvtNext(results, records, TimeoutMilliseconds, 0, ref returned))
            return new EvtCloseSafeHandle(records[0], ownsHandle: true);

        var error = Marshal.GetLastPInvokeError();
        return error == (int)WIN32_ERROR.ERROR_NO_MORE_ITEMS ? null : throw new Win32Exception(error);
    }

    private static unsafe string ToXml(SafeHandle record)
    {
        for (var size = InitialChars; ;)
        {
            var buffer = ArrayPool<char>.Shared.Rent(size);
            try
            {
                fixed (char* text = buffer)
                {
                    var bytes = (uint)(buffer.Length * sizeof(char));
                    if (PInvoke.EvtRender(null, record, (uint)EVT_RENDER_FLAGS.EvtRenderEventXml, bytes, text, out var used, out _))
                        return new string(text, 0, (int)(used / sizeof(char)) - 1);

                    var error = Marshal.GetLastPInvokeError();
                    if (error != (int)WIN32_ERROR.ERROR_INSUFFICIENT_BUFFER || used <= bytes)
                        throw new Win32Exception(error);
                    size = (int)(used / sizeof(char)) + 1;
                }
            }
            finally
            {
                ArrayPool<char>.Shared.Return(buffer);
            }
        }
    }

    private static T Checked<T>(T handle)
        where T : SafeHandle
    {
        if (!handle.IsInvalid)
            return handle;

        var error = Marshal.GetLastPInvokeError();
        handle.Dispose();
        throw new Win32Exception(error);
    }
}
