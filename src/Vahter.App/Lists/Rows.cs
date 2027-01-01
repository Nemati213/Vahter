using System.Globalization;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Vahter.App.Resources;
using Vahter.Core.Processes;
using Vahter.Core.Programs;
using Vahter.Core.Suspension;
using Vahter.Core.Tree;

namespace Vahter.App.Lists;

public interface IIconLoader
{
    /// <summary>Сторона значка в точках экрана. Изменилась, значит значок пора просить заново.</summary>
    int PixelSize => 16;

    /// <summary>Из потока интерфейса. Ответ приходит туда же; не нашлось значка, значит ответа не будет.</summary>
    void Load(string path, Action<ImageSource> ready);
}

/// <summary>Имя и значок: они есть у строки любого списка.</summary>
public abstract class IconRow(IIconLoader icons) : ObservableObject
{
    // Каким размером просили значок. 0 значит ещё не просили
    private int _iconSize;

    public string? Path { get; protected set; }

    public string NameText { get; protected set => SetProperty(ref field, value); } = "";

    /// <summary>Для диктора. Чисел здесь нет, иначе он говорил бы каждую секунду.</summary>
    public string SpokenName { get; protected set => SetProperty(ref field, value); } = "";

    /// <summary>Значок грузится, когда строку впервые показали.</summary>
    public ImageSource? Icon
    {
        get
        {
            if (_iconSize != icons.PixelSize && Path is not null)
            {
                _iconSize = icons.PixelSize;
                icons.Load(Path, image => Icon = image);
            }

            return field;
        }
        private set => SetProperty(ref field, value);
    }

    /// <summary>Окно могло переехать на экран с другим масштабом.</summary>
    protected void RefreshIcon()
    {
        if (_iconSize != 0 && _iconSize != icons.PixelSize)
            OnPropertyChanged(nameof(Icon));
    }
}

/// <summary>Общие ячейки «Процессов» и «Программ». Сообщает об изменении, только если изменился видимый текст.</summary>
public abstract class MetricsRow(IIconLoader icons) : IconRow(icons)
{
    public string CpuText { get; private set => SetProperty(ref field, value); } = "";

    /// <summary>Густота подсветки ячейки процессора.</summary>
    public double CpuTint { get; private set => SetProperty(ref field, value); }

    public string ResidentText { get; private set => SetProperty(ref field, value); } = "";

    public string CommittedText { get; private set => SetProperty(ref field, value); } = "";

    public string IoText { get; private set => SetProperty(ref field, value); } = "";

    protected void UpdateMetrics(ProcessMetrics metrics)
    {
        CpuText = Format.Cpu(metrics);
        CpuTint = !metrics.HasRates ? 0 : metrics.CpuPercent switch
        {
            < 1 => 0,
            < 5 => 0.08,
            < 15 => 0.16,
            < 40 => 0.25,
            _ => 0.36,
        };
        ResidentText = Format.Bytes(metrics.WorkingSetBytes);
        CommittedText = Format.Bytes(metrics.PrivateBytes);
        IoText = Format.Speed(metrics);
        RefreshIcon();
    }
}

public sealed class ProcessRow(ProcessKey key, IIconLoader icons) : MetricsRow(icons), IListRow<ProcessKey, RowData>
{
    private const double IndentStep = 16;

    public ProcessKey Key { get; } = key;

    public string PidText { get; } = key.Pid.ToString(CultureInfo.InvariantCulture);

    public string ImageName { get; private set; } = "";

    public int Level { get; private set; }

    public FreezeState Freeze { get; private set; }

    /// <summary>Есть что размораживать.</summary>
    public bool IsFrozen => Freeze is FreezeState.Frozen or FreezeState.Partly;

    public double Indent { get; private set => SetProperty(ref field, value); }

    public bool HasChildren { get; private set => SetProperty(ref field, value); }

    public bool IsExpanded { get; private set => SetProperty(ref field, value); }

    /// <summary>Показана только ради найденного потомка.</summary>
    public bool IsContext { get; private set => SetProperty(ref field, value); }

    public string StateText { get; private set => SetProperty(ref field, value); } = "";

    public string PathText { get; private set => SetProperty(ref field, value); } = "";

    public void Update(RowData data)
    {
        ImageName = data.Name;
        Level = data.Level;
        Freeze = data.Freeze;
        Path = data.Path;

        var isFolded = data.Descendants > 0 && !data.IsExpanded;
        NameText = isFolded ? Format.Text(Strings.NameWithCount, data.Name, data.Descendants + 1) : data.Name;
        Indent = data.Level * IndentStep;
        HasChildren = data.Descendants > 0;
        IsExpanded = data.IsExpanded;
        IsContext = data.IsContext;
        StateText = data.State;
        PathText = data.Path ?? Strings.NoAccess;
        UpdateMetrics(data.Metrics);
        SpokenName = Speak(data);
    }

    private static string Speak(RowData data)
    {
        var text = $"{data.Name}, {Format.Text(Strings.RowLevel, data.Level + 1)}";
        if (data.Descendants > 0)
        {
            var fold = data.IsExpanded ? Strings.RowExpanded : Strings.RowCollapsed;
            text += $", {fold}, {Format.Text(Strings.RowDescendants, data.Descendants)}";
        }

        return data.State.Length > 0 ? $"{text}, {data.State}" : text;
    }
}

/// <param name="Program">Программа из кадра.</param>
/// <param name="Path">Где лежит.</param>
/// <param name="IsEco">Человек включил ей экономичный режим.</param>
public sealed record ProgramData(ProgramSummary Program, string? Path, bool IsEco = false);

public sealed class ProgramRow(string id, IIconLoader icons) : MetricsRow(icons), IListRow<string, ProgramData>
{
    public string Key { get; } = id;

    public IReadOnlyList<ProcessKey> Roots { get; private set; } = [];

    /// <summary>Человек включил ей экономичный режим.</summary>
    public bool IsEco { get; private set => SetProperty(ref field, value); }

    public string CountText { get; private set => SetProperty(ref field, value); } = "";

    /// <summary>PID самого старого корня: у нескольких cmd.exe одинаковы и имя, и путь.</summary>
    public string PidText { get; private set => SetProperty(ref field, value); } = "";

    public string PathText { get; private set => SetProperty(ref field, value); } = "";

    public void Update(ProgramData data)
    {
        Path = data.Path;
        PathText = data.Path ?? Strings.NoAccess;
        PidText = data.Program.Roots[0].Pid.ToString(CultureInfo.InvariantCulture);
        Roots = data.Program.Roots;
        NameText = data.Program.ImageName;
        ShowEco(data.IsEco);
        CountText = data.Program.ProcessCount.ToString(CultureInfo.InvariantCulture);
        UpdateMetrics(data.Program.Total);
    }

    /// <summary>Режим только что сменили: следующего кадра ждать незачем.</summary>
    public void ShowEco(bool isOn)
    {
        // Сначала слова для диктора: кто узнал о новом режиме, прочтёт уже их
        var name = Format.Text(Strings.NameWithPid, NameText, PidText);
        SpokenName = isOn ? $"{name}, {Strings.Eco}" : name;
        IsEco = isOn;
    }
}
