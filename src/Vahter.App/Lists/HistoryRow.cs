using System.Globalization;
using Vahter.App.Resources;
using Vahter.Core.History;
using Vahter.Core.Processes;

namespace Vahter.App.Lists;

/// <param name="Started">Когда процесс запущен, готовый текст.</param>
public sealed record HistoryData(ConsumerRow Consumer, string Started);

/// <summary>Процесс в «Истории»: его итог за выбранное время. Самого процесса может уже не быть.</summary>
public sealed class HistoryRow(ProcessKey key, IIconLoader icons) : IconRow(icons), IListRow<ProcessKey, HistoryData>
{
    public ProcessKey Key { get; } = key;

    public string PidText { get; } = key.Pid.ToString(CultureInfo.InvariantCulture);

    public string CpuTimeText { get; private set => SetProperty(ref field, value); } = "";

    public string ResidentText { get; private set => SetProperty(ref field, value); } = "";

    public string CommittedText { get; private set => SetProperty(ref field, value); } = "";

    public string IoText { get; private set => SetProperty(ref field, value); } = "";

    public string StartedText { get; private set => SetProperty(ref field, value); } = "";

    public string PathText { get; private set => SetProperty(ref field, value); } = "";

    public void Update(HistoryData data)
    {
        var consumer = data.Consumer;
        Path = consumer.ImagePath;
        NameText = consumer.ImageName;
        SpokenName = Format.Text(Strings.NameWithPid, consumer.ImageName, PidText);
        CpuTimeText = Format.Duration(consumer.CpuTime);
        ResidentText = Format.Bytes(consumer.PeakWorkingSetBytes);
        CommittedText = Format.Bytes(consumer.PeakPrivateBytes);
        IoText = Format.Bytes(consumer.ReadBytes + consumer.WriteBytes);
        StartedText = data.Started;
        PathText = consumer.ImagePath ?? Strings.PathUnknown;
        RefreshIcon();
    }
}
