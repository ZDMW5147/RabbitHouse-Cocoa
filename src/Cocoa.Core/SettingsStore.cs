using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cocoa.Core;

public sealed class SettingsStore(string directory)
{
    public string DirectoryPath { get; } = directory;
    public string FilePath => Path.Combine(DirectoryPath, "settings.json");
    public string? LastWarning { get; private set; }
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public PetSettings Load()
    {
        foreach (var path in new[] { FilePath, FilePath + ".bak" })
        {
            if (!File.Exists(path)) continue;
            try
            {
                var settings = JsonSerializer.Deserialize<PetSettings>(File.ReadAllText(path), JsonOptions);
                if (settings is null) throw new JsonException("空配置");
                settings.Validate();
                return settings;
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            { LastWarning = "配置读取失败，已尝试备份或默认设置：" + ex.Message; }
        }
        return new PetSettings();
    }
    public bool Save(PetSettings settings)
    {
        try
        {
            settings.Validate();
            Directory.CreateDirectory(DirectoryPath);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(settings, JsonOptions));
            if (File.Exists(FilePath)) File.Copy(FilePath, FilePath + ".bak", true);
            File.Move(temp, FilePath, true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { LastWarning = "设置暂时未能写入：" + ex.Message; return false; }
    }
}
