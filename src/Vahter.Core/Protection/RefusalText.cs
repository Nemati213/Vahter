using System.Globalization;
using Vahter.Core.Resources;

namespace Vahter.Core.Protection;

/// <summary>Причина отказа словами для человека. Подходит и для отказа, и для вопроса о подтверждении.</summary>
public static class RefusalText
{
    /// <summary>Для <see cref="RefusalReason.None"/> строка пустая.</summary>
    public static string For(RefusalReason reason) => reason == RefusalReason.None
        ? string.Empty
        : RefusalTexts.ResourceManager.GetString(reason.ToString(), CultureInfo.CurrentUICulture) ?? RefusalTexts.Unknown;
}
