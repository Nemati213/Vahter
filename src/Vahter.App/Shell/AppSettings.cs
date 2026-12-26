using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vahter.App.Shell;

/// <summary>То, что приложение помнит между запусками.</summary>
public interface IAppSettings
{
    /// <summary>Человек уже знает, что крестик убирает окно к часам, а не закрывает Vahter.</summary>
    bool IsTrayExplained { get; set; }
}

/// <summary>Настройки в файле JSON. Не прочитались или не записались: Vahter просто объяснит ещё раз.</summary>
public sealed class JsonAppSettings(string path) : IAppSettings
{
    private Content? _content;

    public bool IsTrayExplained
    {
        get => Load().TrayExplained;
        set => Save(Load() with { TrayExplained = value });
    }

    private Content Load()
    {
        if (_content is not null)
            return _content;

        try
        {
            _content = JsonSerializer.Deserialize(File.ReadAllBytes(path), SettingsJson.Default.Content);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            // Файла ещё нет или он испорчен
        }

        return _content ??= new Content(TrayExplained: false);
    }

    private void Save(Content content)
    {
        _content = content;
        try
        {
            // Целиком и заменой: сбой посередине не оставит половину файла
            var temporary = path + ".tmp";
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(content, SettingsJson.Default.Content));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // До конца работы настройка действует и так
        }
    }

    internal sealed record Content(bool TrayExplained);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(JsonAppSettings.Content))]
internal sealed partial class SettingsJson : JsonSerializerContext;
