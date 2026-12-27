namespace Vahter.App.ViewModels;

/// <summary>Страница со списком, строки которого меняются сами.</summary>
public interface IRowsPage
{
    /// <summary>true перед обновлением списка, false после: страница возвращает фокус на место.</summary>
    event Action<bool>? RowsChanging;
}
