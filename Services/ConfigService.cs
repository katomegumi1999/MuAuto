using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using MuAuto.Models;

namespace MuAuto.Services;

public class ConfigService : IConfigService
{
    private readonly string _configFilePath;
    private readonly ILoggerService? _logger;

    public string ConfigFilePath => _configFilePath;

    public ConfigService(ILoggerService? logger = null)
    {
        _logger = logger;
        _configFilePath = Path.Combine(AppContext.BaseDirectory, "config.json");

        // 若旧路径 AppData 存在配置且 exe 同目录无配置，自动迁移
        try
        {
            if (!File.Exists(_configFilePath))
            {
                string oldConfig = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "MuAuto", "config.json");
                if (File.Exists(oldConfig))
                {
                    File.Copy(oldConfig, _configFilePath, true);
                    _logger?.Info($"已从历史路径平滑迁移配置文件至 exe 同目录: {_configFilePath}");
                }
            }
        }
        catch
        {
        }
    }

    public AppConfig Load()
    {
        try
        {
            if (File.Exists(_configFilePath))
            {
                string json = File.ReadAllText(_configFilePath);
                var config = JsonSerializer.Deserialize(json, MuAutoJsonContext.Default.AppConfig);
                if (config != null)
                {
                    _logger?.Info("配置文件加载成功");
                    return config;
                }
            }
        }
        catch (Exception ex)
        {
            _logger?.Error("加载配置文件失败，将使用默认配置", ex);
        }

        var defaultConfig = new AppConfig();
        SaveSync(defaultConfig);
        return defaultConfig;
    }

    public async Task SaveAsync(AppConfig config)
    {
        try
        {
            string json = JsonSerializer.Serialize(config, MuAutoJsonContext.Default.AppConfig);
            await File.WriteAllTextAsync(_configFilePath, json);
            _logger?.Info("配置文件已保存");
        }
        catch (Exception ex)
        {
            _logger?.Error("保存配置文件失败", ex);
        }
    }

    private void SaveSync(AppConfig config)
    {
        try
        {
            string json = JsonSerializer.Serialize(config, MuAutoJsonContext.Default.AppConfig);
            File.WriteAllText(_configFilePath, json);
        }
        catch
        {
            // Ignore
        }
    }
}
