using System.Collections;
using System.Globalization;
using Vahter.App.Resources;

namespace Vahter.App.Tests;

public sealed class StringsTests
{
    [Theory]
    [InlineData("ru-RU")]
    [InlineData("en-US")]
    public void Interface_is_russian_whatever_the_windows_language(string culture)
    {
        Assert.Equal("Вахтер", Strings.ResourceManager.GetString(nameof(Strings.AppName), new CultureInfo(culture)));
    }

    [Fact]
    public void No_text_is_empty()
    {
        var texts = Strings.ResourceManager.GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: true);

        Assert.NotNull(texts);
        Assert.All(texts.Cast<DictionaryEntry>(), text => Assert.False(string.IsNullOrWhiteSpace((string?)text.Value), $"{text.Key}"));
    }
}
