using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using OwlAI.Models;

namespace OwlAI.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _settingsPath;

    public SettingsService(string? customPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            _settingsPath = customPath;
        }
        else
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            _settingsPath = Path.Combine(appData, "OwlAI", "settings.json");
        }
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                var json = File.ReadAllText(_settingsPath);
                var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (settings is not null)
                {
                    HydrateEnvironmentFallbacks(settings);
                    return settings;
                }
            }
        }
        catch
        {
            // Fall back to defaults if file is unreadable or malformed.
        }

        var defaults = new AppSettings();
        HydrateEnvironmentFallbacks(defaults);
        return defaults;
    }

    public void Save(AppSettings settings)
    {
        var dir = Path.GetDirectoryName(_settingsPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(_settingsPath, json);
    }

    private static void HydrateEnvironmentFallbacks(AppSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.GeminiApiKey))
            settings.GeminiApiKey = Environment.GetEnvironmentVariable("GEMINI_API_KEY") ?? string.Empty;
        if (string.IsNullOrWhiteSpace(settings.GroqApiKey))
            settings.GroqApiKey = Environment.GetEnvironmentVariable("GROQ_API_KEY") ?? string.Empty;
        if (string.IsNullOrWhiteSpace(settings.OpenAiApiKey))
            settings.OpenAiApiKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY") ?? string.Empty;
        if (string.IsNullOrWhiteSpace(settings.OpenRouterApiKey))
            settings.OpenRouterApiKey = Environment.GetEnvironmentVariable("OPENROUTER_API_KEY") ?? string.Empty;
    }
}

