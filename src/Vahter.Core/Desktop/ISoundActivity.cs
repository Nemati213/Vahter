namespace Vahter.Core.Desktop;

/// <summary>Кто сейчас играет или записывает звук.</summary>
public interface ISoundActivity
{
    /// <summary>PID тех, у кого звук идёт прямо сейчас. null: узнать не удалось. Можно вызывать из любого потока.</summary>
    IReadOnlySet<int>? GetProcessIds();
}
