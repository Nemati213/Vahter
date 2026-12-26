using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Vahter.App.ViewModels;

namespace Vahter.App.Shell;

/// <summary>
/// Держит клавиатурный фокус на строке списка. Перестановка пересоздаёт элемент строки, а завершённый процесс
/// уносит её совсем: сам по себе фокус ушёл бы на окно, а следующая стрелка увела бы его в поиск.
/// </summary>
internal sealed class RowFocus(ListView list)
{
    /// <summary>Для страницы, которую наполняет служба: следит за её списком сам.</summary>
    public static RowFocus ForPage(FrameworkElement page, ListView list)
    {
        var focus = new RowFocus(list);
        page.DataContextChanged += (_, e) =>
        {
            if (e.OldValue is ServicePageViewModel old)
                old.RowsChanging -= focus.Keep;
            if (e.NewValue is ServicePageViewModel model)
                model.RowsChanging += focus.Keep;
        };
        list.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown)
                focus.BeforeArrow();
        };
        return focus;
    }

    private object? _row;
    private int _index;
    private bool _isHeld;
    private bool _isAway;

    /// <param name="isStarting">true перед обновлением списка, false после.</param>
    public void Keep(bool isStarting)
    {
        if (isStarting)
            BeforeChange();
        else
            AfterChange();
    }

    public void BeforeChange()
    {
        // Человек вернулся и уже выбрал строку, а отложенный возврат фокуса ещё не сработал: прежняя строка не нужна
        if (_isAway && FocusedRow is not null)
            _isAway = false;

        if (!_isAway)
            Remember();
        else if (_row is not null)
            _index = list.Items.IndexOf(_row);
    }

    public void AfterChange()
    {
        if (!_isHeld)
            return;

        // Строка исчезла: её место заняла соседняя
        if (_row is not null && !list.Items.Contains(_row))
            _row = list.Items.Count == 0 ? null : list.Items[Math.Clamp(_index, 0, list.Items.Count - 1)];
        if (!_isAway)
            Restore();
    }

    /// <summary>Фокус на время уходит в меню, диалог или другое окно.</summary>
    public void Leave()
    {
        if (_isAway)
            return;
        Remember();
        _isAway = _isHeld;
    }

    /// <summary>Меню или диалог закрылись. Их собственный возврат фокуса мог попасть на чужую строку, поэтому он не в счёт.</summary>
    public void Return()
    {
        if (!_isAway)
            return;
        _isAway = false;
        Restore();
    }

    /// <summary>Человек вернулся в окно. Мог вернуться щелчком в другое место, тогда фокус уже там.</summary>
    public void ReturnToWindow()
    {
        if (FocusedRow is null && Keyboard.FocusedElement is null or Window or ListView)
            Return();
        else
            _isAway = false;
    }

    /// <summary>Человек попросил показать эту строку.</summary>
    public void GoTo(object row)
    {
        _isHeld = true;
        _isAway = false;
        _row = row;
        _index = list.Items.IndexOf(row);
        ScrollToRow();
    }

    /// <summary>Строка за краем, и фокус ждёт на самом списке: стрелка должна пойти от строки, а не от списка.</summary>
    public void BeforeArrow()
    {
        if (!list.IsKeyboardFocused)
            return;
        Remember();
        if (_row is not null)
            ScrollToRow();
    }

    private object? FocusedRow =>
        Keyboard.FocusedElement is ListViewItem item && ReferenceEquals(ItemsControl.ItemsControlFromItemContainer(item), list)
            && list.ItemContainerGenerator.ItemFromContainer(item) is var row && row != DependencyProperty.UnsetValue
            ? row
            : null;

    private void Remember()
    {
        _isHeld = list.IsKeyboardFocusWithin;
        _row = _isHeld ? FocusedRow ?? list.SelectedItem ?? _row : null;
        _index = _row is null ? -1 : list.Items.IndexOf(_row);
        if (_index < 0)
            _row = null;
    }

    private void ScrollToRow()
    {
        // Пока список не разложен, прокрутка откладывается, и фокусировать было бы нечего
        list.UpdateLayout();
        list.ScrollIntoView(_row);
        Restore();
    }

    private void Restore()
    {
        if (_row is not null && ReferenceEquals(FocusedRow, _row))
            return;

        list.UpdateLayout();
        if (_row is null || list.ItemContainerGenerator.ContainerFromItem(_row) is not UIElement row)
        {
            list.Focus();
            return;
        }

        // После клавиатуры ListBox сам выделяет строку, если фокус пришёл на неё изнутри списка. Место завершённого
        // процесса заняла соседняя строка, и «Закрыть» целилось бы в неё. Поэтому фокус приходит как бы снаружи
        if (!ReferenceEquals(list.SelectedItem, _row))
            Keyboard.ClearFocus();
        row.Focus();
    }
}
