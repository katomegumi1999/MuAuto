using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MuAuto.Models;
using MuAuto.Services;

namespace MuAuto.ViewModels;

/// <summary>
/// 脚本库页：脚本＝磁盘上的文件，任务只是"引用"其中一个。
///
/// <para>
/// 这样"先建脚本、再配任务"才成立：同一个脚本可以被多个任务复用，
/// 改一次脚本所有引用它的任务都会用新版本，不用逐个任务去粘贴。
/// </para>
/// </summary>
public partial class MainViewModel
{
    private readonly ScriptLibrary _scriptLibrary = new(Path.Combine(AppContext.BaseDirectory, "scripts"));

    /// <summary>脚本目录（exe 同目录的 scripts/）。</summary>
    public string ScriptsDirectoryPath => _scriptLibrary.DirectoryPath;

    /// <summary>脚本库里现有的脚本，和磁盘同步。</summary>
    public ObservableCollection<ScriptEntry> ScriptFiles { get; } = [];

    [ObservableProperty]
    private ScriptEntry? _selectedScript;

    /// <summary>编辑框里的脚本正文：选中时从文件读，点保存时写回文件。</summary>
    [ObservableProperty]
    private string _scriptEditorContent = "";

    /// <summary>编辑框上方那个类型下拉，改完点保存才会真的换扩展名。</summary>
    [ObservableProperty]
    private TaskScriptType _scriptEditorType = TaskScriptType.PowerShell;

    /// <summary>脚本库标签页的下标（0 起）。「编辑」按钮靠它跳过去。</summary>
    [ObservableProperty]
    private int _selectedTabIndex;

    /// <summary>脚本库在第几个 Tab。插在「定时任务」前面，对应"先建脚本、再配任务"的顺序。</summary>
    public const int ScriptsTabIndex = 3;

    /// <summary>脚本库页底部的提示。</summary>
    public string ScriptSafetyNote =>
        "脚本就是 scripts/ 目录下的 .ps1 / .vbs / .bat 文件，可以直接在资源管理器里增删改，回来点 🔄 刷新即可。"
        + " 以当前用户权限执行，请只放你信任的内容。";

    /// <summary>任务页的「编辑」按钮：跳到脚本库并选中这个任务正在用的脚本。</summary>
    [RelayCommand]
    private void EditSelectedTaskScript()
    {
        ScriptEntry? entry = SelectedTaskScript;

        if (entry is null)
        {
            AppendLog(TaskLog, LogLevel.Warn, "这个任务还没选脚本，先在「📄 脚本库」里创建或选择");
        }
        else
        {
            SelectedScript = entry;
        }

        SelectedTabIndex = ScriptsTabIndex;
    }

    /// <summary>"共 N 个脚本"这类汇总。</summary>
    public string ScriptFilesSummaryText
    {
        get
        {
            if (ScriptFiles.Count == 0)
            {
                return "还没有脚本，点「＋ 新建脚本」开始";
            }

            int checkedCount = ScriptFiles.Count(static entry => entry.IsChecked);
            int usedTasks = ScheduledTasks.Count(static task => !string.IsNullOrWhiteSpace(task.ScriptFileName));

            return $"共 {ScriptFiles.Count} 个脚本文件 · 已选 {checkedCount} · 被 {usedTasks} 个任务引用";
        }
    }

    /// <summary>选中脚本的详细信息（文件名、大小、被谁用）。</summary>
    public string ScriptInfoText
    {
        get
        {
            if (SelectedScript is null)
            {
                return "选一个脚本，或新建一个";
            }

            int used = ScheduledTasks.Count(t =>
                string.Equals(t.ScriptFileName, SelectedScript.FileName, StringComparison.OrdinalIgnoreCase));

            string usedText = used == 0 ? "没有任务引用它" : $"{used} 个任务在用它";

            return $"{SelectedScript.FileName} · {SelectedScript.SizeText} · {usedText}";
        }
    }

    public bool HasSelectedScript => SelectedScript is not null;

    partial void OnSelectedScriptChanged(ScriptEntry? value)
    {
        OnPropertyChanged(nameof(HasSelectedScript));
        OnPropertyChanged(nameof(ScriptInfoText));

        // 切换脚本时把正文从文件读进来；读不到就提示，不要静默留空
        if (value is null)
        {
            ScriptEditorContent = "";
            return;
        }

        ScriptEditorType = value.ScriptType;

        try
        {
            ScriptEditorContent = _scriptLibrary.ReadContent(value.FileName);
        }
        catch (Exception ex)
        {
            ScriptEditorContent = "";
            AppendLog(TaskLog, LogLevel.Error, $"读取脚本 {value.FileName} 失败：{ex.Message}");
        }

    }

    /// <summary>
    /// 重新扫盘并与列表合并。
    ///
    /// 合并而不是重建：<c>Scan()</c> 每次都会 new 一批 <see cref="ScriptEntry"/>，
    /// 直接替换集合会让 ComboBox 的 SelectedItem 指向"已经不在集合里"的旧实例，
    /// 界面上表现为选中项突然变空。
    /// </summary>
    private void RefreshScriptFiles(string? selectFileName = null)
    {
        string? keep = selectFileName ?? SelectedScript?.FileName;

        List<ScriptEntry> scanned = _scriptLibrary.Scan();
        var scannedNames = scanned
            .Select(static entry => entry.FileName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        for (int i = ScriptFiles.Count - 1; i >= 0; i--)
        {
            if (!scannedNames.Contains(ScriptFiles[i].FileName))
            {
                ScriptFiles.RemoveAt(i);
            }
        }

        foreach (ScriptEntry found in scanned)
        {
            ScriptEntry? existing = ScriptFiles.FirstOrDefault(
                entry => string.Equals(entry.FileName, found.FileName, StringComparison.OrdinalIgnoreCase));

            if (existing is not null)
            {
                existing.UpdateStats(found.SizeBytes, found.UpdatedAt);
                continue;
            }

            int insertAt = 0;
            while (insertAt < ScriptFiles.Count
                   && string.Compare(ScriptFiles[insertAt].DisplayName, found.DisplayName,
                       StringComparison.CurrentCultureIgnoreCase) < 0)
            {
                insertAt++;
            }

            ScriptFiles.Insert(insertAt, found);
        }

        SelectedScript = keep is null
            ? ScriptFiles.FirstOrDefault()
            : ScriptFiles.FirstOrDefault(entry => string.Equals(entry.FileName, keep, StringComparison.OrdinalIgnoreCase))
              ?? ScriptFiles.FirstOrDefault();

        OnPropertyChanged(nameof(ScriptFilesSummaryText));
        OnPropertyChanged(nameof(ScriptInfoText));
        OnPropertyChanged(nameof(SelectedTaskScript));
    }

    // ================= 命令 =================

    [RelayCommand]
    private void AddScriptFile()
    {
        try
        {
            var type = ScriptEditorType;
            ScriptEntry created = _scriptLibrary.Create($"脚本 {ScriptFiles.Count + 1}", type, DefaultScript(type));

            RefreshScriptFiles(created.FileName);
            SelectedScript = ScriptFiles.FirstOrDefault(entry =>
                string.Equals(entry.FileName, created.FileName, StringComparison.OrdinalIgnoreCase));

            AppendLog(TaskLog, LogLevel.Success, $"已新建脚本 {created.FileName}（{ScriptLibrary.TypeOf(created.FileName)}）");
        }
        catch (Exception ex)
        {
            AppendLog(TaskLog, LogLevel.Error, $"新建脚本失败：{ex.Message}");
        }
    }

    [RelayCommand]
    private async Task SaveScriptFileAsync()
    {
        if (SelectedScript is null) return;

        ScriptEntry entry = SelectedScript;
        string oldFileName = entry.FileName;

        try
        {
            string desiredName = entry.DisplayName;

            // 名字或类型变了 → 文件要跟着改名（扩展名由类型决定）
            string newFileName = _scriptLibrary.Rename(oldFileName, desiredName, ScriptEditorType);

            // 内容永远写一遍：用户可能只是改了内容
            _scriptLibrary.WriteContent(newFileName, ScriptEditorContent);

            if (!string.Equals(newFileName, oldFileName, StringComparison.OrdinalIgnoreCase))
            {
                // 改名后要把引用它的任务一起指过来，否则任务就"找不到脚本"了
                foreach (ScheduledTask task in ScheduledTasks)
                {
                    if (string.Equals(task.ScriptFileName, oldFileName, StringComparison.OrdinalIgnoreCase))
                    {
                        task.ScriptFileName = newFileName;
                    }
                }
            }

            RefreshScriptFiles(newFileName);

            AppendLog(TaskLog, LogLevel.Success,
                string.Equals(newFileName, oldFileName, StringComparison.OrdinalIgnoreCase)
                    ? $"已保存脚本 {newFileName}"
                    : $"已保存并重命名：{oldFileName} → {newFileName}");

            await SaveConfigAsync();
        }
        catch (Exception ex)
        {
            AppendLog(TaskLog, LogLevel.Error, $"保存脚本失败：{ex.Message}");
        }
    }

    [RelayCommand]
    private void RefreshScriptList()
    {
        RefreshScriptFiles();
        AppendLog(TaskLog, LogLevel.Info, $"脚本库已刷新：{ScriptFiles.Count} 个文件");
    }

    [RelayCommand]
    private void OpenScriptsFolder()
    {
        try
        {
            Directory.CreateDirectory(ScriptsDirectoryPath);
            Process.Start(new ProcessStartInfo("explorer.exe") { Arguments = ScriptsDirectoryPath });
        }
        catch (Exception ex)
        {
            AppendLog(TaskLog, LogLevel.Error, $"打开脚本目录失败：{ex.Message}");
        }
    }

    /// <summary>从外部 .ps1 / .vbs / .bat / .cmd 复制一份进脚本库（原文件删了也不影响）。</summary>
    [RelayCommand]
    private async Task ImportScriptToLibraryAsync()
    {
        string path = (ImportScriptPath ?? "").Trim().Trim('"');

        if (path.Length == 0)
        {
            AppendLog(TaskLog, LogLevel.Warn, "请填写要导入的脚本路径");
            return;
        }

        try
        {
            if (!File.Exists(path))
            {
                AppendLog(TaskLog, LogLevel.Error, $"找不到文件：{path}");
                return;
            }

            string fileName = Path.GetFileName(path);

            if (!ScriptLibrary.IsScriptFile(fileName))
            {
                AppendLog(TaskLog, LogLevel.Warn, "只支持 .ps1 / .vbs / .bat / .cmd");
                return;
            }

            // 按字节读、自己探测编码，不能用 File.ReadAllText：
            // 那个在无 BOM 时一律当 UTF-8，从别处拷来的 GBK 脚本会被解成一堆 U+FFFD，
            // 再按新编码写回去就等于把乱码固化了（原文件删掉后彻底没救）。
            string content = Services.ScriptLibrary.DecodeBytes(File.ReadAllBytes(path));
            var type = ScriptLibrary.TypeOf(fileName);

            ScriptEntry created = _scriptLibrary.Create(ScriptLibrary.ScriptBaseName(fileName), type, content);

            RefreshScriptFiles(created.FileName);
            SelectedScript = ScriptFiles.FirstOrDefault(entry =>
                string.Equals(entry.FileName, created.FileName, StringComparison.OrdinalIgnoreCase));

            AppendLog(TaskLog, LogLevel.Success,
                $"已导入 {fileName} → {created.FileName}（复制到 scripts/，不再依赖原文件）");

            await SaveConfigAsync();
        }
        catch (Exception ex)
        {
            AppendLog(TaskLog, LogLevel.Error, $"导入脚本失败：{ex.Message}");
        }
    }

    /// <summary>新建脚本时的初始内容。</summary>
    /// <remarks>internal 是为了让自检能断言模板里没有坑（比如别再写 chcp 65001）。</remarks>
    internal static string DefaultScript(TaskScriptType type) => type switch
    {
        TaskScriptType.PowerShell =>
            "# MuAuto 脚本（PowerShell）" + Environment.NewLine
            + "# 以当前用户权限执行，请只放你信任的内容" + Environment.NewLine
            + "Write-Output \"任务开始于 $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')\"",

        TaskScriptType.Vbs =>
            "' MuAuto 脚本（VBScript）" + Environment.NewLine
            + "' 以当前用户权限执行，请只放你信任的内容" + Environment.NewLine
            + "WScript.Echo \"任务开始于 \" & Now",

        // 批处理模板：不带 chcp，所以按 GBK 落盘、执行时外层 chcp 936，两头对齐。
        // 用户自己加 `chcp 65001` 也支持 —— 那时文件会自动按 UTF-8（无 BOM）保存，
        // 执行时就不再注入 936，让脚本自己的代码页说了算。两条路都自洽。
        TaskScriptType.Batch =>
            "@echo off" + Environment.NewLine
            + "rem MuAuto 脚本（批处理）" + Environment.NewLine
            + "rem 以当前用户权限执行，请只放你信任的内容" + Environment.NewLine
            + "echo 任务开始于 %date% %time%",

        _ => "",
    };

}
