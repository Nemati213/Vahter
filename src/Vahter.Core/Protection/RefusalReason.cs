namespace Vahter.Core.Protection;

/// <summary>
/// Почему действие не разрешено. Текст для человека лежит в ресурсах, здесь только код.
/// </summary>
public enum RefusalReason
{
    None,

    /// <summary>Не удалось узнать, что это за процесс.</summary>
    Unknown,

    /// <summary>Ядро Windows и его служебные процессы.</summary>
    Kernel,

    /// <summary>Помечен Windows как критический.</summary>
    Critical,

    /// <summary>Защищённый процесс (PPL).</summary>
    Protected,

    /// <summary>Microsoft Defender и «Безопасность Windows».</summary>
    Defender,

    /// <summary>Вход, рабочий стол, шрифты и другие опоры сеанса Windows.</summary>
    WindowsSession,

    /// <summary>svchost: внутри службы Windows, останавливать надо конкретную службу.</summary>
    ServiceHost,

    /// <summary>Служба Windows или другой программы: её останавливают как службу, а не закрывают.</summary>
    Service,

    /// <summary>Процесс другого пользователя или другого сеанса.</summary>
    OtherSession,

    /// <summary>Оболочка Windows: заморозь её, и до кнопки «Разморозить» будет не добраться.</summary>
    Shell,

    /// <summary>Виртуальная машина (WSL, Hyper-V): её надо выключать изнутри.</summary>
    VirtualMachine,

    /// <summary>Имя системное, а папка чужая: похоже на подделку. Нужно подтверждение.</summary>
    Impostor,

    /// <summary>Работает от имени системы или другого пользователя, и Windows не даёт узнать о нём больше.</summary>
    SystemOwned,

    /// <summary>Программа, из которой запущен Vahter: вместе с ней закроется и он. Нужно подтверждение.</summary>
    Ancestor,

    /// <summary>Сам Vahter.</summary>
    Self,

    /// <summary>Проводник: пропадут рабочий стол и панель задач. Нужно подтверждение.</summary>
    Explorer,

    /// <summary>Дерево Проводника: в нём почти все программы пользователя.</summary>
    ExplorerTree,

    /// <summary>Файл лежит в папке Windows. Закрыть такую программу можно, а запретить ей запускаться нельзя.</summary>
    PartOfWindows,
}
