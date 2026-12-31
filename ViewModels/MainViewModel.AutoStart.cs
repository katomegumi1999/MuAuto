using CommunityToolkit.Mvvm.ComponentModel;
using MuAuto.Services;

namespace MuAuto.ViewModels;

/// <summary>
/// 开机自启：设置页勾选后写入/删除当前用户注册表 Run 项
/// （HKCU\Software\Microsoft\Windows\CurrentVersion\Run）。
///
/// 注册表是唯一事实来源：启动时以注册表实际内容为准回填复选框，
/// 避免"配置里写着开启、实际注册表项被删或指向旧路径"的假开启状态。
/// </summary>
public partial class MainViewModel
{
    /// <summary>回填/回滚复选框时置位，避免把程序内部赋值当成用户操作去写注册表。</summary>
    private bool _suppressAutoStartWrite;

    /// <summary>最近一次写注册表失败的原因（成功后清空）。</summary>
    private string? _autoStartError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutoStartStatusText))]
    private bool _autoStartEnabled;

    public string AutoStartStatusText
    {
        get
        {
            if (!string.IsNullOrEmpty(_autoStartError))
            {
                return _autoStartError;
            }

            return AutoStartEnabled
                ? $"已开启：登录 Windows 后自动启动 {_autoStartService.ExecutablePath}"
                : "已关闭：登录 Windows 后不会自动启动";
        }
    }

    /// <summary>构造函数里调用：按注册表实际状态回填，不写注册表。</summary>
    private void InitializeAutoStart()
    {
        bool actual = false;
        try
        {
            actual = _autoStartService.IsEnabled();
        }
        catch
        {
            // 读注册表失败按未开启处理，不能拖垮启动
        }

        _autoStartError = null;
        _config.Ui.AutoStart = actual;

        _suppressAutoStartWrite = true;
        try
        {
            AutoStartEnabled = actual;
        }
        finally
        {
            _suppressAutoStartWrite = false;
        }

        OnPropertyChanged(nameof(AutoStartStatusText));
    }

    partial void OnAutoStartEnabledChanged(bool value)
    {
        // 加载配置 / 程序内部回填回滚都不写注册表
        if (_isLoadingConfig || _suppressAutoStartWrite) return;

        if (_autoStartService.TrySetEnabled(value, out string? error))
        {
            _autoStartError = null;
            _config.Ui.AutoStart = value;
            _logger.Info(value ? "已开启开机自启（写入 HKCU Run 项）" : "已关闭开机自启（已删除 HKCU Run 项）");
        }
        else
        {
            _autoStartError = $"设置开机自启失败：{error}";
            _logger.Warn(_autoStartError);

            // 写注册表失败（被安全软件拦截等）时把复选框退回真实状态，
            // 界面不能显示"已开启"而实际没生效
            _suppressAutoStartWrite = true;
            try
            {
                AutoStartEnabled = !value;
            }
            finally
            {
                _suppressAutoStartWrite = false;
            }
        }

        OnPropertyChanged(nameof(AutoStartStatusText));
    }
}
