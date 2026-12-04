using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.Input;

namespace FlyEnv.Ui.ViewModels;

/// <summary>
/// 设置 VM：全局配置文件（config.json）编辑分区（拆分自 SettingsViewModel，
/// 与通用设置（settings.json）分开，避免单文件越线）。字段由主分部持有。
/// </summary>
public sealed partial class SettingsViewModel
{
    /// <summary>打开全局配置文件（载入内容 + 路径提示）。</summary>
    [RelayCommand]
    private async Task OpenConfigAsync()
    {
        try
        {
            ConfigText = await _readFile(_configPath, CancellationToken.None).ConfigureAwait(true);
            StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.SettingsConfigOpened, _configPath);
        }
        catch (Exception ex)
        {
            ConfigText = "{}";
            StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.SettingsInvalidConfig, ex.Message);
        }
    }

    /// <summary>保存全局配置（写回 config.json；JSON 非法拒绝落盘）。</summary>
    [RelayCommand]
    private async Task SaveConfigAsync()
    {
        try
        {
            _ = JsonSerializer.Deserialize<JsonElement>(ConfigText);
            await _writeFile(_configPath, ConfigText, CancellationToken.None).ConfigureAwait(true);
            StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.SettingsConfigSaved, _configPath);
        }
        catch (Exception ex)
        {
            StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.SettingsInvalidConfig, ex.Message);
        }
    }

    /// <summary>载入默认配置（空对象占位）。</summary>
    [RelayCommand]
    private void LoadDefaultConfig()
    {
        ConfigText = "{}";
        StatusText = UiStrings.SettingsConfigDefault;
    }

    /// <summary>另存为（写入指定路径；JSON 非法拒绝落盘）。View 层弹保存对话框后调用。</summary>
    /// <param name="targetPath">目标文件路径。</param>
    public async Task SaveConfigAsAsync(string targetPath)
    {
        try
        {
            _ = JsonSerializer.Deserialize<JsonElement>(ConfigText);
            await _writeFile(targetPath, ConfigText, CancellationToken.None).ConfigureAwait(true);
            StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.SettingsConfigSaved, targetPath);
        }
        catch (Exception ex)
        {
            StatusText = string.Format(CultureInfo.CurrentCulture, UiStrings.SettingsInvalidConfig, ex.Message);
        }
    }
}
