using System;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using MuAuto.Services;

namespace MuAuto.Models;

/// <summary>
/// 脚本库里的一个脚本。**它是磁盘上的一支实体文件**，不是配置里的一段文本。
/// </summary>
/// <remarks>
/// 之所以不做成"配置里存内容 + 再落一份文件"，是为了避免两份真相：
/// 以前任务的 <c>ScriptContent</c> 会在每次执行时重写文件，用户如果在记事本里
/// 直接改了 <c>.ps1</c>，界面上看到的和实际跑的就不一样了。现在文件才是唯一来源。
///
/// 这个类不参与 JSON 序列化，所以可以放心用 <c>[ObservableProperty]</c>。
/// </remarks>
public sealed partial class ScriptEntry : ObservableObject
{
    public ScriptEntry(string fileName, TaskScriptType scriptType, long sizeBytes, DateTime updatedAt)
    {
        FileName = fileName;
        ScriptType = scriptType;
        _displayName = Path.GetFileNameWithoutExtension(fileName);
        _sizeBytes = sizeBytes;
        _updatedAt = updatedAt;
    }

    /// <summary>磁盘上的文件名（含扩展名），任务就是靠它引用脚本的。</summary>
    public string FileName { get; }

    public TaskScriptType ScriptType { get; }

    /// <summary>列表里的勾选状态（只用于批量管理，不落盘）。</summary>
    [ObservableProperty]
    private bool _isChecked;

    /// <summary>可编辑的显示名（不含扩展名）。改完点保存才会真正重命名文件。</summary>
    [ObservableProperty]
    private string _displayName;

    [ObservableProperty]
    private long _sizeBytes;

    [ObservableProperty]
    private DateTime _updatedAt;

    public string TypeText => TaskScriptTypeNames.Short(ScriptType);

    public string SizeText => SizeBytes < 1024
        ? $"{SizeBytes} B"
        : $"{SizeBytes / 1024.0:0.#} KB";

    /// <summary>列表里的一行副标题。</summary>
    public string SummaryText => $"{TypeText} · {SizeText} · 改于 {UpdatedAt:MM-dd HH:mm}";

    /// <summary>重新扫盘后刷新大小和修改时间（文件名和类型不会变）。</summary>
    public void UpdateStats(long sizeBytes, DateTime updatedAt)
    {
        SizeBytes = sizeBytes;
        UpdatedAt = updatedAt;
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(SummaryText));
    }
}
