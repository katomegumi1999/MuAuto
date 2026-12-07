using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using MuAuto.Models;

namespace MuAuto.ViewModels;

/// <summary>
/// 列表的勾选管理：脚本库和任务列表都支持"勾一批再批量删"。
///
/// <para>
/// 勾选状态放在模型上（<see cref="ScriptEntry.IsChecked"/> / <see cref="ScheduledTask.IsChecked"/>），
/// 但任务的 IsChecked 标了 <c>[JsonIgnore]</c>，不会写进配置文件。
/// </para>
/// </summary>
public partial class MainViewModel
{
    private bool _selectionTrackingAttached;

    /// <summary>
    /// 订阅集合变化，给每个元素挂上 PropertyChanged —— 这样界面上的勾选一变，
    /// "已选 N"和"全选"的三态就能跟着刷新。只需挂一次。
    /// </summary>
    private void AttachSelectionTracking()
    {
        if (_selectionTrackingAttached) return;

        _selectionTrackingAttached = true;

        ScriptFiles.CollectionChanged += (_, args) =>
        {
            if (args.OldItems is not null)
            {
                foreach (ScriptEntry entry in args.OldItems)
                {
                    entry.PropertyChanged -= OnTrackedItemChanged;
                }
            }

            if (args.NewItems is not null)
            {
                foreach (ScriptEntry entry in args.NewItems)
                {
                    entry.PropertyChanged += OnTrackedItemChanged;
                }
            }

            OnPropertyChanged(nameof(ScriptFilesSummaryText));
            OnPropertyChanged(nameof(AllScriptsChecked));
        };

        ScheduledTasks.CollectionChanged += (_, args) =>
        {
            if (args.OldItems is not null)
            {
                foreach (ScheduledTask task in args.OldItems)
                {
                    task.PropertyChanged -= OnTrackedItemChanged;
                }
            }

            if (args.NewItems is not null)
            {
                foreach (ScheduledTask task in args.NewItems)
                {
                    task.PropertyChanged += OnTrackedItemChanged;
                }
            }

            OnPropertyChanged(nameof(ScheduledTasksSummaryText));
            OnPropertyChanged(nameof(AllTasksChecked));
        };
    }

    private void OnTrackedItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            // ScriptEntry 和 ScheduledTask 的勾选属性同名，这里只能按字符串合并处理
            case "IsChecked":
                OnPropertyChanged(nameof(AllScriptsChecked));
                OnPropertyChanged(nameof(AllTasksChecked));
                OnPropertyChanged(nameof(ScriptFilesSummaryText));
                OnPropertyChanged(nameof(ScheduledTasksSummaryText));
                break;

            case nameof(ScriptEntry.DisplayName):
                OnPropertyChanged(nameof(ScriptFilesSummaryText));
                break;
        }
    }

    /// <summary>三态：全勾选 true、一个都没勾 false、勾了一部分 null。</summary>
    private static bool? CombineChecked(int total, int checkedCount)
        => total == 0 || checkedCount == 0 ? false : checkedCount == total ? true : null;

    /// <summary>脚本列表的"全选"。</summary>
    public bool? AllScriptsChecked
    {
        get => CombineChecked(ScriptFiles.Count, ScriptFiles.Count(static entry => entry.IsChecked));
        set
        {
            if (value is null) return;      // 三态的中间态不做任何事

            foreach (ScriptEntry entry in ScriptFiles)
            {
                entry.IsChecked = value.Value;
            }

            OnPropertyChanged();
        }
    }

    /// <summary>任务列表的"全选"。</summary>
    public bool? AllTasksChecked
    {
        get => CombineChecked(ScheduledTasks.Count, ScheduledTasks.Count(static task => task.IsChecked));
        set
        {
            if (value is null) return;

            foreach (ScheduledTask task in ScheduledTasks)
            {
                task.IsChecked = value.Value;
            }

            OnPropertyChanged();
        }
    }

    /// <summary>
    /// 批量删脚本。<b>不落配置</b>，只动磁盘 + 刷新列表 —— 命令层再负责日志和保存，
    /// 拆开是为了能直接单测（自检里调这个方法不会写脏 config.json）。
    /// </summary>
    /// <returns>实际删掉的文件数，以及被跳过的原因说明。</returns>
    internal (int Deleted, List<string> Skipped) DeleteScriptFiles(IEnumerable<ScriptEntry> targets)
    {
        int deleted = 0;
        var skipped = new List<string>();

        foreach (ScriptEntry entry in targets)
        {
            int used = ScheduledTasks.Count(task =>
                string.Equals(task.ScriptFileName, entry.FileName, StringComparison.OrdinalIgnoreCase));

            if (used > 0)
            {
                skipped.Add($"{entry.FileName}（{used} 个任务在用）");
                continue;
            }

            try
            {
                _scriptLibrary.Delete(entry.FileName);
                deleted++;
            }
            catch (Exception ex)
            {
                skipped.Add($"{entry.FileName}（{ex.Message}）");
            }
        }

        if (deleted > 0)
        {
            RefreshScriptFiles();
        }

        return (deleted, skipped);
    }

    /// <summary>批量移除任务。<b>不落配置</b>，理由同上。</summary>
    internal int RemoveTasks(IEnumerable<ScheduledTask> targets)
    {
        List<ScheduledTask> list = targets.ToList();

        foreach (ScheduledTask task in list)
        {
            ScheduledTasks.Remove(task);
        }

        if (list.Count > 0)
        {
            SelectedTask = ScheduledTasks.FirstOrDefault();

            OnPropertyChanged(nameof(ScheduledTasksSummaryText));
            OnPropertyChanged(nameof(ScriptFilesSummaryText));
        }

        return list.Count;
    }

    /// <summary>
    /// 危险操作前问一句。用 Win32 MessageBox 而不是 Avalonia 对话框：
    /// VM 里没有 TopLevel，为了一个确认框去注入窗口服务不值得。
    /// 默认按钮是"否"——这类操作不可撤销，顺手回车不该删东西。
    /// </summary>
    private static bool ConfirmDelete(string title, string message)
        => Windows.NativeMethods.MessageBox(
               IntPtr.Zero,
               message,
               title,
               Windows.NativeMethods.MB_YESNO
               | Windows.NativeMethods.MB_ICONWARNING
               | Windows.NativeMethods.MB_DEFBUTTON2) == Windows.NativeMethods.IDYES;

    /// <summary>确认框正文：列出前几个名字，剩下的只报数量。</summary>
    private static string BuildDeletePrompt(string what, IReadOnlyList<string> names, string tail)
    {
        const int MaxShown = 8;

        string detail = string.Join("\n", names.Take(MaxShown).Select(static name => "· " + name));
        if (names.Count > MaxShown)
        {
            detail += $"\n… 等共 {names.Count} 个";
        }

        return $"确定要删除这 {names.Count} 个{what}吗？\n\n{detail}\n\n{tail}";
    }

    /// <summary>
    /// 批量删除脚本。只删<b>勾选</b>的那些；一条都没勾就什么都不做（提示去勾）。
    /// 仍被任务引用的脚本会跳过并说明原因 —— 否则那些任务到点会静默失败。
    /// </summary>
    /// <remarks>
    /// 不做"没勾就删当前选中项"的兜底：一次误点就会把正在看的那条删掉，
    /// 而删文件是不可撤销的。宁可点了没反应再提示一句。
    /// </remarks>
    [RelayCommand]
    private async Task DeleteCheckedScriptsAsync()
    {
        List<ScriptEntry> targets = ScriptFiles.Where(static entry => entry.IsChecked).ToList();

        if (targets.Count == 0)
        {
            AppendLog(TaskLog, LogLevel.Warn, "先勾选要删除的脚本（每行最左边的方框），再点「删除所选」");
            return;
        }

        if (!ConfirmDelete("删除脚本文件",
                BuildDeletePrompt(
                    "脚本文件",
                    targets.Select(static entry => entry.FileName).ToList(),
                    "文件会从 scripts\\ 目录直接删掉，无法恢复；被任务引用的会被跳过。")))
        {
            AppendLog(TaskLog, LogLevel.Info, "已取消删除脚本");
            return;
        }

        (int deleted, List<string> skipped) = DeleteScriptFiles(targets);

        // 一个都没删就别写配置：既没意义，也会让"自检不该改配置"这类约束失效
        if (deleted > 0)
        {
            await SaveConfigAsync();
        }

        if (deleted > 0)
        {
            AppendLog(TaskLog, LogLevel.Success, $"已删除 {deleted} 个脚本文件");
        }

        if (skipped.Count > 0)
        {
            string detail = string.Join("；", skipped.Take(4));
            if (skipped.Count > 4) detail += $" 等 {skipped.Count} 个";

            AppendLog(TaskLog, LogLevel.Warn, "以下脚本没删：" + detail);
        }
    }

    /// <summary>批量删除任务。脚本文件是独立资产，一个都不动。</summary>
    [RelayCommand]
    private async Task DeleteCheckedTasksAsync()
    {
        List<ScheduledTask> targets = ScheduledTasks.Where(static task => task.IsChecked).ToList();

        if (targets.Count == 0)
        {
            AppendLog(TaskLog, LogLevel.Warn, "先勾选要删除的任务（每行最左边的方框），再点「删除所选」");
            return;
        }

        if (!ConfirmDelete("删除定时任务",
                BuildDeletePrompt(
                    "任务",
                    targets.Select(static task => task.DisplayName).ToList(),
                    "只删任务本身，脚本文件仍留在脚本库；删除后无法恢复。")))
        {
            AppendLog(TaskLog, LogLevel.Info, "已取消删除任务");
            return;
        }

        int removed = RemoveTasks(targets);

        AppendLog(TaskLog, LogLevel.Warn,
            $"已删除 {removed} 个任务（脚本文件仍留在脚本库，可被其他任务复用）");

        await SaveConfigAsync();
    }
}
