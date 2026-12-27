# Интерфейс Vahter: решения
Метки: **[И]** проверено по исходникам `lepoco/wpfui`, тег 4.3.0 (коммит 153baad). **[Т]** из трекера WPF-UI, сам не воспроизводил. **[П]** предположение или знание по памяти, проверить при сборке. Код ниже не компилировался; цифры ЦП и памяти не измерялись.
## 1. WPF-UI 4.3.0
XAML: `xmlns:ui="http://schemas.lepo.co/wpfui/2022/xaml"`. C#: `Wpf.Ui` (службы), `Wpf.Ui.Controls`, `Wpf.Ui.Appearance`, `Wpf.Ui.Markup`, `Wpf.Ui.Abstractions`.

| Имя | Что важно |
|---|---|
| `FluentWindow` | По умолчанию `WindowBackdropType=None`, `ExtendsContentIntoTitleBar=False`. Mica без `ExtendsContentIntoTitleBar=True` бросает `InvalidOperationException` [И] |
| `TitleBar` | `Title`, `Icon`, `Header`, `CenterContent` (сюда поиск), `TrailingContent` [И]. Ловит ли поиск в `CenterContent` мышь, проверить вручную [П] |
| `NavigationView` | `PaneDisplayMode=Left`, `IsPaneOpen`, `CompactPaneLength`, `OpenPaneLength`, `MenuItems`, `FooterMenuItems`, `Transition`, `TransitionDuration`, `SetPageProviderService(...)` [И] |
| `NavigationViewItem` | `Content`, `Icon`, `TargetPageType`, `InfoBadge`, `NavigationCacheMode` (по умолчанию `Disabled`) [И] |
| `ThemesDictionary`, `ControlsDictionary` | `Theme="HighContrast"` не ставить: класс ищет `HighContrast.xaml`, а в библиотеке есть только HC1, HC2, HCBlack, HCWhite [И] |
| `ContentDialogService` | `SetDialogHost(ContentDialogHost)`. Перегрузка с `ContentPresenter` и `GetDialogHost()` помечены `Obsolete`: при `-warnaserror` сборка упадёт [И] |
| `ContentDialog` | `Title`, `Content`, `PrimaryButtonText`, `CloseButtonText`, `PrimaryButtonAppearance`, `DefaultButton`. У `SimpleContentDialogCreateOptions` по умолчанию `Primary` [И] |
| `SnackbarService` | `SetSnackbarPresenter(SnackbarPresenter)`, `Show(title, message, ControlAppearance, IconElement?, TimeSpan)`. Без presenter бросает исключение [И] |
| `InfoBar` | `Title`, `Message`, `Severity` (`Informational/Success/Warning/Error`), `IsOpen`, `IsClosable` [И]. Кнопки ставить рядом, а не внутрь: показ `Content` не проверен [П] |
| `SymbolIcon` | Рисует встроенный шрифт Fluent System Icons, **не** Segoe Fluent Icons [И] |
| `FontIcon` | `Glyph`, `FontFamily`. Для родных значков: `FontFamily="{StaticResource SegoeFluentIcons}"` [И] |
### Подключение
```xml
<ResourceDictionary.MergedDictionaries>   <!-- App.xaml, без StartupUri -->
    <ui:ThemesDictionary Theme="Light" />
    <ui:ControlsDictionary />
</ResourceDictionary.MergedDictionaries>
```
```xml
<ui:FluentWindow ExtendsContentIntoTitleBar="True" WindowBackdropType="Mica"
                 FontFamily="Segoe UI Variable Text, Segoe UI" MinWidth="720" MinHeight="480">
  <Grid>
    <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition/></Grid.RowDefinitions>
    <ui:TitleBar Title="Vahter"/>
    <ui:NavigationView x:Name="Nav" Grid.Row="1" PaneDisplayMode="Left" IsPaneOpen="False"
                       IsBackButtonVisible="Collapsed" Transition="None" TransitionDuration="0"/>
    <ui:SnackbarPresenter x:Name="Snackbar" Grid.Row="1" VerticalAlignment="Bottom"/>
    <ui:ContentDialogHost x:Name="DialogHost" Grid.RowSpan="2"/>
  </Grid>
</ui:FluentWindow>
```
```csharp
// Пакет WPF-UI.DependencyInjection не нужен: интерфейс из одного метода [И]
sealed class PageProvider(IServiceProvider sp) : INavigationViewPageProvider
{ public object? GetPage(Type pageType) => sp.GetRequiredService(pageType); }
// singleton: MainWindow, страницы, IContentDialogService, ISnackbarService, INavigationViewPageProvider
Nav.SetPageProviderService(pages); dialogs.SetDialogHost(DialogHost); snackbars.SetSnackbarPresenter(Snackbar);
```
Корневой странице обязательно `ScrollViewer.CanContentScroll="False"`. Иначе `NavigationView` оборачивает её в `DynamicScrollViewer` [И], список получает бесконечную высоту и виртуализация пропадает.
### Тема вслед за Windows
`SystemThemeWatcher.Watch(window, WindowBackdropType.Mica, true)` работает по имени файла темы из реестра: для `aero.theme`, Glow, Sunrise и других ответ зашит, на `AppsUseLightTheme` смотрит только в остальных случаях [И]. Открытые жалобы: #1735 (4.3.0), #1656 (4.2.0) [Т]. Поэтому свой `ThemeService`:
- Читать `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\AppsUseLightTheme` (0 = тёмная) и `SystemParameters.HighContrast`. Только чтение.
- Менять по `SystemEvents.UserPreferenceChanged`, в потоке интерфейса, с отпиской при выходе [П].
- Вызывать `ApplicationThemeManager.Apply(theme, WindowBackdropType.Mica, false)`, затем `ApplicationAccentColorManager.ApplySystemAccent()`. Обычный `Apply` оттенки акцента вычисляет сам, а `ApplySystemAccent` берёт настоящие из Windows [И].
- `Watch` при этом не вызывать, иначе он перебьёт тему.
### Известные проблемы
- `ui:ListView` ставит `VirtualizationMode=Standard` [И]: `Recycling` задать явно на самом элементе.
- `ui:GridViewColumn` при каждом измерении каждой строки лезет в закрытые поля WPF через рефлексию [И]. Брать обычный `GridViewColumn` внутри `ui:GridView`, с фиксированной `Width`.
- Стиль `ui:ListViewItem` выбирает шаблон триггером [И], поэтому `Template` в производном стиле не победит. Свой `ItemContainerStyle` писать без `BasedOn`.
- `DataGrid` в высокой контрастности краснеет: #1241, #1403 [Т]. `ui:TreeViewItem` ссылается на несуществующий `TreeViewItemFocusVisual` [И] и может упасть при фокусе с клавиатуры, #1780 [Т].
- Mica отключает ClearType, #1746 [Т]. Принимаем: так же выглядят системные окна.
- Частая перерисовка в `NavigationView` дорожает с ростом окна, #1745 [Т]. Замерить на развёрнутом окне; если дорого, убрать список из `NavigationView`.
## 2. Дерево: `ui:ListView` + `ui:GridView`, плоский список
| | Вывод |
|---|---|
| `TreeView` | Нет столбцов, сортировка и выделение привязаны к контейнерам, вложенная виртуализация. Нет |
| `DataGrid` | Каждая ячейка — отдельный элемент управления, тяжелее [П]; красный фон в высокой контрастности. Нет |
| `ListView` + `GridView` | Один контейнер на строку, столбцы, стандартная виртуализация. **Берём** |

```xml
<ui:ListView ItemsSource="{Binding Rows}" SelectedItem="{Binding Selected}" SelectionMode="Single"
             VirtualizingPanel.IsVirtualizing="True" VirtualizingPanel.VirtualizationMode="Recycling"
             VirtualizingPanel.ScrollUnit="Item" ScrollViewer.CanContentScroll="True">
  <ui:ListView.View><ui:GridView AllowsColumnReorder="False">
    <GridViewColumn Width="300" Header="Имя" CellTemplate="{StaticResource NameCell}"/>
    <GridViewColumn Width="76"  Header="ЦП"  CellTemplate="{StaticResource CpuCell}"/>
  </ui:GridView></ui:ListView.View>
</ui:ListView>
```
Без `ICollectionView`, группировки и `CollectionView.Refresh()`: они пересоздают строки. Сортировка, поиск и раскрытие считаются в Core, вне потока интерфейса; на выходе готовый упорядоченный список видимых строк.

```csharp
public sealed record RowData(ProcessKey Key, string Name, int Level, bool HasChildren, bool IsExpanded,
    RowState State, double Cpu, long Resident, long Committed, long DiskBps);
public sealed class ProcessRow(ProcessKey key) : ObservableObject
{
    int _cpu10 = -1; string _cpuText = ""; double _cpuTint;
    public ProcessKey Key { get; } = key;
    public string CpuText { get => _cpuText; private set => SetProperty(ref _cpuText, value); }
    public double CpuTint { get => _cpuTint; private set => SetProperty(ref _cpuTint, value); }
    public void Update(RowData d)
    {
        // Сравниваем округлённое число: строка создаётся, только если изменился видимый текст
        int cpu10 = (int)Math.Round(d.Cpu * 10);
        if (cpu10 != _cpu10) { _cpu10 = cpu10; CpuText = Format.Cpu(cpu10); CpuTint = Tint.ForCpu(cpu10); }
        // так же память (шаг 0,1 МБ), диск, уровень, состояние
    }
}
public void Apply(IReadOnlyList<RowData> target)          // только поток интерфейса
{
    _index.Clear();
    for (int i = 0; i < target.Count; i++) _index[target[i].Key] = i;
    for (int i = Rows.Count - 1; i >= 0; i--)
        if (!_index.ContainsKey(Rows[i].Key)) Rows.RemoveAt(i);
    for (int i = 0; i < target.Count; i++)
    {
        var d = target[i];
        if (!_byKey.TryGetValue(d.Key, out var row)) _byKey[d.Key] = row = new ProcessRow(d.Key);
        row.Update(d);
        if (i < Rows.Count && ReferenceEquals(Rows[i], row)) continue;
        // Строка ушла вниз: переносим её одну, а не сдвигаем все остальные
        if (i + 1 < Rows.Count && ReferenceEquals(Rows[i + 1], row))
        { Rows.Move(i, Math.Min(_index[Rows[i].Key], Rows.Count - 1)); continue; }
        int from = IndexOf(row, i + 1);                   // линейный поиск по ссылке
        if (from < 0) Rows.Insert(i, row); else Rows.Move(from, i);
    }
}
```
- `Rows` — `ObservableCollection<ProcessRow>`. `Reset` и `Clear` запрещены: теряются выделение и прокрутка. `_byKey` чистить от процессов, которых нет в снимке.
- Раскрытие хранить в `HashSet<ProcessKey>`, выделение — по `ProcessKey`. Выбранный процесс завершился: панель показывает «Процесс завершён», выделение на соседа не перескакивает.
- `Move` сфокусированной строки может увести клавиатурный фокус [П]: запомнить `ProcessKey` до `Apply` и вернуть фокус после.
- Логика слияния проверена моделью на JS: 20 000 случайных списков без ошибок; строка сверху вниз среди 450 — одно перемещение. Повторить тестом на C#.

**Порядок без прыжков.** Сортировать братьев внутри родителя по сглаженному за 3 с значению, при равенстве по прежнему месту, затем по `ProcessKey`. Пока указатель двигается над списком или идёт ввод с клавиатуры (и ещё 3 с), а также при открытом меню или диалоге: числа обновляются, порядок и состав закреплены, завершённые строки остаются с пометкой «завершён». Действие всегда привязано к `ProcessKey`, взятому при открытии меню, а не к номеру строки.

**Свёрнутая ветка** показывает сумму вместе с дочерними и счётчик: `chrome.exe (12)`. Раскрытая — только своё. Иначе прожорливый ребёнок спрятан.

**Память.** Для «В оперативке» брать `WorkingSetPrivateSize`: поле есть в том же снимке `NtQuerySystemInformation`. Обычный working set при сложении считает общие страницы несколько раз. Для «Выделено» — `PrivatePageCount`.

Если 1% ЦП не выйдет: сначала замер в Release, затем заменить `TextBlock` в числовых ячейках на лёгкий элемент с постоянным размером и `OnRender`.
## 3. Раскладка в стиле «Диспетчера задач»
```
┌ Vahter ──────────[ Поиск по имени, пути или PID ]──────────  –  □  × ┐
│ ≡ │ Процессы                    Закрыть  Заморозить  Приоритет  ⋯     │
│ ▤ │ (!) Оперативка заканчивается. Больше всего занимают: …            │
│ ▦ │ Имя            ЦП 34%  В оперативке  Выделено   Диск   PID  Путь  │
│   │ ▾ ▣ explorer    0,3%      92,1 МБ    140,5 МБ    0     5120  C:\… │
│   │   ▸ ▣ chrome (12) 8,1%    1,4 ГБ      2,9 ГБ    0,2    8844  C:\… │
│   │   ❄ game.exe  заморожен                                           │
│ ⚙ ├───────────────────────────────────────────────────────────────────┤
│   │ Оперативка 13,2 из 15,7 ГБ ▓▓▓░  Предел выделения 21 из 24 ГБ ▓▓░ │
└───┴───────────────────────────────────────────────────────────────────┘
```
Слева свёрнутая панель: «Процессы», «Программы», внизу «Параметры». Незавершённые разделы не показывать. Команды сверху справа, те же в контекстном меню. Сведения о выбранном — справа, 320 px, открываются Enter или «Свойства»; уже 1000 px — поверх списка.

| Состояние | Как видно без цвета |
|---|---|
| Родитель завершён | Строка на верхнем уровне, в сведениях «Запустил: родитель завершён» |
| Заморожен | Значок паузы и слово «заморожен», вместо «Заморозить» — «Разморозить» |
| Заморожен частично | В процессе работает поток, который Windows добавила после заморозки (`native.md`). Рядом с «Разморозить» появляется «Доморозить», без вопроса: заморозить человек уже решил |
| Разморожен извне | Vahter его замораживал, но не стоит ни один поток. Кнопка снова «Заморозить». При выходе и после сбоя о нём не спрашивать |
| Недоступен | Значок замка, «нет доступа» вместо пути, в неизвестных ячейках «—», а не 0 |
| Действие запрещено | Кнопка неактивна, причина текстом под кнопками, а не только в подсказке |
| Идёт первый снимок | «Собираю список процессов…» |
| Поиск пуст | «Ничего не найдено по запросу „…“» и кнопка «Очистить поиск» |

Поиск оставляет родителей найденного приглушёнными, чтобы было видно, кто запустил.

**Клавиши.** Delete — закрыть, Shift+Delete — закрыть дерево, Ctrl+F — поиск, Esc — очистить поиск. Вправо: раскрыть, затем к первому ребёнку. Влево: свернуть, затем к родителю. Shift+F10 — меню.

**Диктор.** У строки `AutomationProperties.Name` только из устойчивого: «chrome.exe, уровень 2, свёрнуто, 11 дочерних, заморожен». Числа туда не класть, иначе он будет говорить каждую секунду. У кнопок-значков имена обязательны. Нехватку памяти объявлять один раз через `RaiseNotificationEvent` [П]: своих peer-классов у `InfoBar` и `Snackbar` я не нашёл.
### Ресурсы
Проверены в Light, Dark и всех четырёх HC [И]; подключать через `DynamicResource`:

| Где | Ключ |
|---|---|
| Текст основной / второй / слабый / выключен | `TextFillColorPrimaryBrush` / `…SecondaryBrush` / `…TertiaryBrush` / `…DisabledBrush` |
| Наведение и выделение строки | `SubtleFillColorSecondaryBrush`; полоска 3 px слева `ListViewItemPillFillBrush` |
| Подложка панели сведений и её рамка | `LayerFillColorDefaultBrush`, `CardStrokeColorDefaultBrush` |
| Разделители | `DividerStrokeColorDefaultBrush` |
| Внимание / опасность | `SystemFillColorCautionBrush`, `SystemFillColorCriticalBrush`, фоны `…CautionBackgroundBrush`, `…CriticalBackgroundBrush` |
| Полосы памяти | `ProgressBarForeground` (стандартный `ProgressBar`) |

Акцент живёт в `Accent.xaml` и меняется кодом [И]: `AccentFillColorDefaultBrush`, `AccentTextFillColorPrimaryBrush`; текст поверх — `TextOnAccentFillColorPrimaryBrush`.
Стили текста [И]: `CaptionTextBlockStyle` 12, `BodyTextBlockStyle` 14, `BodyStrongTextBlockStyle` 14 полужирный, `SubtitleTextBlockStyle` 20, `TitleTextBlockStyle` 28.
Радиусы [И]: `ControlCornerRadius` 4, `OverlayCornerRadius` 4, `PopupCornerRadius` 8. Высота строки `ListViewItemMinHeight` = 32 [И]; совпадает ли с «Диспетчером задач», сравнить на экране [П]. Рамка фокуса: `DefaultControlFocusVisualStyle` [И].
Шрифт: ключ `ContentControlThemeFontFamily` равен «Segoe Ui», и стили библиотеки его не используют [И], поэтому шрифт задаём на окне. `Segoe UI Variable Text/Display/Small` и `Segoe Fluent Icons` на этой машине есть, проверено.
Глифы Segoe Fluent Icons [П], сверить глазами: поиск E721, закрыть E711, пауза E769, пуск E768, ещё E712, замок E72E, параметры E713, внимание E7BA.

**Подсветка нагрузки.** Под цифрой отдельный `Border` с `AccentFillColorDefaultBrush`, прозрачность ступенями 0 / 0,08 / 0,16 / 0,25 / 0,36. Цифра видна всегда и сама не прозрачная. В высокой контрастности подложку прятать, а выделенную строку красить `SystemColors.HighlightBrush` и `HighlightTextBrush`.
## 4. Значки процессов
- Интерфейс `IIconSource` в Core возвращает пиксели (BGRA, ширина, высота), реализация в `Vahter.Native`, `BitmapSource` создаёт App и вызывает `Freeze()`.
- `SHDefExtractIconW` под нужный размер [П], сразу `DestroyIcon`. Один фоновый поток с очередью; сначала видимые строки. До готовности — общий значок.
- Кэш по полному пути без учёта регистра, до 300 записей, неудачи тоже помнить. Одинаковые пути (`chrome.exe`, `svchost.exe`) дают один объект.
## 5. Тексты
| Место | Текст |
|---|---|
| Столбцы | Имя · ЦП · В оперативке · Выделено · Диск · PID · Путь |
| Подсказка «В оперативке» | Сколько памяти занято прямо сейчас. Примерно столько освободится, если закрыть программу |
| Подсказка «Выделено» | Сколько памяти Windows обещала программе. Часть может лежать на диске в файле подкачки. Когда общий предел исчерпан, программы падают, даже если оперативка свободна |
| Кнопки | Закрыть · Закрыть дерево · Заморозить · Разморозить · Приоритет · Ядра · Открыть папку |
| Приоритет | Низкий · Ниже обычного · Обычный · Выше обычного · Высокий |
| Закрыть | **Закрыть chrome.exe (PID 8844)?** Несохранённые данные пропадут. [Закрыть] [Отмена] |
| Закрыть дерево | **Закрыть chrome.exe и ещё 11 процессов?** Несохранённые данные во всех пропадут. [Закрыть 12 процессов] [Отмена] |
| explorer | **Закрыть Проводник?** Пропадут рабочий стол и панель задач, пока он не запустится снова. [Закрыть Проводник] [Отмена] |
| Заморозить | **Заморозить game.exe?** Программа перестанет отвечать, пока вы её не разморозите. Память не освободится. [Заморозить] [Отмена] |
| После сбоя | Остались замороженные процессы: 2. [Разморозить] [Показать] |
| Мало оперативки | Оперативка заканчивается: свободно 0,6 ГБ. Больше всего занимают: chrome (1,4 ГБ), game (1,1 ГБ) |
| Близок предел | Windows почти исчерпала предел выделения: осталось 1,1 ГБ. Программы могут начать падать. Больше всего выделено: … |
| Отказы | Это системный процесс, без него Windows упадёт · Процесс защищён Windows · Это защита от вирусов, Vahter её не трогает · Не удалось проверить, что это за процесс, поэтому действие запрещено · Нужны права администратора |
| Итог | Закрыт chrome.exe · Процесс уже завершился |

В диалогах дерева и Проводника `DefaultButton="Close"`, чтобы случайный Enter ничего не закрыл; для одного процесса — `Primary`.
## 6. Свёрнутое окно
По `StateChanged` и `IsVisibleChanged`: полный снимок, `Apply` и загрузку значков остановить; раз в 5 с проверять только память системы, чтобы предупреждение сработало. При развороте сразу сделать снимок и `Apply`; ЦП считать по реально прошедшему времени. На другой странице список не обновлять. Таймер — `PeriodicTimer` в фоне; если `Apply` не успел, тик пропустить, а не копить.
