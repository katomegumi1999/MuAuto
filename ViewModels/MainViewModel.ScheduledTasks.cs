using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MuAuto.Models;
using MuAuto.Services;

namespace MuAuto.ViewModels;

/// <summary>
/// 定时任务页：任务列表、编辑、调度与执行。
/// 拆成 partial 文件是为了不让 MainViewModel.cs 继续膨胀。
/// </summary>
public partial class MainViewModel
{
    public ObservableCollection<ScheduledTask> ScheduledTasks { get; } = [];

    /// <summary>下拉框用：可选的脚本类型 / 周期 / 星期。</summary>
    public IReadOnlyList<TaskScriptType> AvailableScriptTypes { get; } =
        [TaskScriptType.PowerShell, TaskScriptType.Vbs, TaskScriptType.Batch];

    public IReadOnlyList<TaskRepeatMode> AvailableRepeatModes { get; } =
        [TaskRepeatMode.Once, TaskRepeatMode.Daily, TaskRepeatMode.Weekly, TaskRepeatMode.Interval];

    public IReadOnlyList<DayOfWeek> AvailableWeekDays { get; } =
        [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday,
         DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday];

    [ObservableProperty]
    private ScheduledTask? _selectedTask;

    /// <summary>"从文件导入"用的路径输入框（不做文件选择器，避免依赖 TopLevel）。</summary>
    [ObservableProperty]
    private string _importScriptPath = "";

    /// <summary>
    /// 任务页那个"脚本"下拉。任务本身只存文件名，选脚本＝改文件名，
    /// 这样同一个脚本能被多个任务共用。
    /// </summary>
    public ScriptEntry? SelectedTaskScript
    {
        get
        {
            if (SelectedTask is null || string.IsNullOrWhiteSpace(SelectedTask.ScriptFileName))
            {
                return null;
            }

            return ScriptFiles.FirstOrDefault(entry =>
                string.Equals(entry.FileName, SelectedTask.ScriptFileName, StringComparison.OrdinalIgnoreCase));
        }
        set
        {
            if (SelectedTask is null || value is null) return;

            if (string.Equals(SelectedTask.ScriptFileName, value.FileName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            SelectedTask.ScriptFileName = value.FileName;
            OnPropertyChanged();
            OnPropertyChanged(nameof(TaskScriptInfoText));
            OnPropertyChanged(nameof(ScriptInfoText));
        }
    }

    /// <summary>任务页显示的"这个任务用哪个脚本"。</summary>
    public string TaskScriptInfoText
    {
        get
        {
            if (SelectedTask is null)
            {
                return "";
            }

            if (string.IsNullOrWhiteSpace(SelectedTask.ScriptFileName))
            {
                return "还没选脚本 —— 到「📄 脚本库」里先创建，再回来选";
            }

            ScriptEntry? entry = SelectedTaskScript;

            return entry is null
                ? $"脚本 {SelectedTask.ScriptFileName} 在磁盘上已不存在"
                : $"{entry.FileName} · {entry.TypeText} · {entry.SizeText}";
        }
    }

    /// <summary>汇总文案：多少任务、几个启用。</summary>
    public string ScheduledTasksSummaryText
    {
        get
        {
            if (ScheduledTasks.Count == 0)
            {
                return "还没有任务，点「＋ 新建任务」开始";
            }

            int enabledCount = ScheduledTasks.Count(static task => task.Enabled);
            int checkedCount = ScheduledTasks.Count(static task => task.IsChecked);

            return $"共 {ScheduledTasks.Count} 个任务，{enabledCount} 个已启用 · 已选 {checkedCount}";
        }
    }

    /// <summary>
    /// 正在执行的任务 → 它自己的取消源。
    /// 原来的 HashSet 只能回答"在不在跑"，无法中断；换成 CTS 之后
    /// 「停止执行」才有东西可以 Cancel，<c>pause</c> 卡死也不用去杀进程/退程序了。
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, CancellationTokenSource> _runningTasks =
        new(StringComparer.Ordinal);

    private Avalonia.Threading.DispatcherTimer? _taskTimer;

    /// <summary>有没有任务正在跑 —— 界面上「⏹ 停止全部执行」的可用状态绑它。</summary>
    [ObservableProperty]
    private bool _isAnyTaskRunning;

    partial void OnSelectedTaskChanged(ScheduledTask? value)
    {
        OnPropertyChanged(nameof(HasSelectedTask));
        OnPropertyChanged(nameof(TaskNextRunText));
        OnPropertyChanged(nameof(SelectedTaskScript));
        OnPropertyChanged(nameof(TaskScriptInfoText));
    }

    public bool HasSelectedTask => SelectedTask is not null;

    /// <summary>选中任务的"下次运行"提示。</summary>
    public string TaskNextRunText =>
        SelectedTask is null
            ? "—"
            : ScheduledTaskSchedule.DescribeNextRun(SelectedTask, DateTime.Now);

    // ================= 初始化 / 持久化 =================

    /// <summary>构造函数里调用：扫脚本库、把任务装进列表，最后启动调度器。</summary>
    private void InitializeScheduledTasks(AppConfig config)
    {
        AttachSelectionTracking();

        // 启动时把 .bat 归一到"在本程序里一定能跑"的形态：GBK + 无 BOM + CRLF + 不切代码页。
        // 这四项都是实测出来的硬约束（UTF-8 中文会被当双字节读歪、BOM 让首行不是命令、
        // LF 会把切错行、脚本内 chcp 65001 会让中文整片变 ▯）。直接改好，不留一堆备份文件。
        foreach (string fixedFile in _scriptLibrary.NormalizeBatchScripts())
        {
            AppendLog(TaskLog, LogLevel.Info,
                $"{fixedFile} 已修正为可直接运行（GBK 编码 / 无 BOM / CRLF 换行 / 不切代码页）");
        }

        RefreshScriptFiles();

        ScheduledTasks.Clear();

        if (config.ScheduledTasks is { Count: > 0 })
        {
            foreach (ScheduledTask task in config.ScheduledTasks)
            {
                if (string.IsNullOrWhiteSpace(task.Id))
                {
                    task.Id = DateTime.Now.ToString("yyyyMMddHHmmssfff");
                }

                ScheduledTasks.Add(task);
            }
        }

        SelectedTask = ScheduledTasks.FirstOrDefault();
        OnPropertyChanged(nameof(ScheduledTasksSummaryText));
        OnPropertyChanged(nameof(ScriptFilesSummaryText));

        StartTaskScheduler();

        if (ScheduledTasks.Count > 0)
        {
            AppendLog(TaskLog, LogLevel.Info,
                $"已载入 {ScheduledTasks.Count} 个定时任务，{ScheduledTasks.Count(static t => t.Enabled)} 个已启用");
        }

        // 启用了却没有可用脚本的任务：启动时明确提醒一次。
        // 不靠调度器每秒去撞（那样会把任务日志刷满），运行时这类任务在状态里显示「缺少脚本」。
        var brokenTasks = ScheduledTasks
            .Where(task => task.Enabled && !_scriptLibrary.Exists(task.ScriptFileName))
            .Select(static task => task.DisplayName)
            .ToList();

        if (brokenTasks.Count > 0)
        {
            AppendLog(TaskLog, LogLevel.Warn,
                $"{brokenTasks.Count} 个已启用的任务没有可用脚本，到点不会执行："
                + string.Join("、", brokenTasks) + "（到「📄 脚本库」建一个再在任务里选中）");
        }

        // 先算一遍状态，别让列表在第一次 tick 之前显示成默认的"待执行"
        RefreshTaskStates(DateTime.Now);

        if (ScriptFiles.Count > 0)
        {
            AppendLog(TaskLog, LogLevel.Info, $"脚本库：{ScriptFiles.Count} 个脚本（{ScriptsDirectoryPath}）");
        }
    }

    /// <summary>SyncViewModelToConfig 里调用。</summary>
    private void SyncScheduledTasksToConfig()
    {
        _config.ScheduledTasks = ScheduledTasks.ToList();
    }

    /// <summary>调度器：每秒看一眼有没有到点的任务。</summary>
    private void StartTaskScheduler()
    {
        if (_taskTimer is not null) return;

        _taskTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _taskTimer.Tick += (_, _) => CheckScheduledTasks();
        _taskTimer.Start();
    }

    private void StopTaskScheduler()
    {
        _taskTimer?.Stop();
        _taskTimer = null;
    }

    private void CheckScheduledTasks()
    {
        DateTime now = DateTime.Now;

        // 先刷状态：哪怕一个任务都没到点，界面上的"待执行 / 已过期"也得跟着时间走
        RefreshTaskStates(now);

        if (ScheduledTasks.Count == 0) return;

        foreach (ScheduledTask task in ScheduledTasks)
        {
            if (!task.Enabled) continue;
            if (_runningTasks.ContainsKey(task.Id)) continue;

            // 没脚本就别触发：否则每秒 tick 都会走一遍执行流程、报一条"缺少脚本"，
            // 把日志刷满而用户什么也得不到。这类任务在状态里显示"缺少脚本"，启动时单独提醒一次。
            if (!_scriptLibrary.Exists(task.ScriptFileName)) continue;

            // 注意：这里必须用 ComputeDueRun（"现在该不该跑"），不能用 ComputeNextRun（"下次什么时候跑"）。
            // 后者对 Once / Daily / Weekly 永远返回未来时刻，跟 now 比大小恒为"不触发"——
            // 定时功能曾经就是这样整体失效的，四种模式里只有 Interval 侥幸能跑。
            if (ScheduledTaskSchedule.ComputeDueRun(task, now) is null) continue;

            _ = ExecuteScheduledTaskAsync(task, "定时触发");
        }
    }

    /// <summary>把每个任务的运行状态刷一遍。每秒一次，内部自己判断"真的变了才通知"。</summary>
    private void RefreshTaskStates(DateTime now)
    {
        for (int i = 0; i < ScheduledTasks.Count; i++)
        {
            ScheduledTask task = ScheduledTasks[i];
            task.RefreshRunState(now, _runningTasks.ContainsKey(task.Id));
        }

        SyncAnyTaskRunning();
    }

    /// <summary>同步「有没有任务在跑」，顺手更新按钮可用性。</summary>
    private void SyncAnyTaskRunning()
    {
        bool any = _runningTasks.Count > 0;
        if (IsAnyTaskRunning == any) return;

        IsAnyTaskRunning = any;
        StopRunningTasksCommand.NotifyCanExecuteChanged();
    }

    // ================= 执行 =================

    private async Task ExecuteScheduledTaskAsync(ScheduledTask task, string trigger)
    {
        // 先确认脚本在：没有脚本就别占着"正在执行"的坑，也别写 LastRunTime
        string scriptFileName = task.ScriptFileName ?? "";

        if (string.IsNullOrWhiteSpace(scriptFileName) || !_scriptLibrary.Exists(scriptFileName))
        {
            task.LastResult = "缺少脚本";
            task.LastSucceeded = false;
            AppendLog(TaskLog, LogLevel.Error,
                $"「{task.DisplayName}」没有可用的脚本文件 —— 到「📄 脚本库」选一个（当前写着 " +
                (string.IsNullOrWhiteSpace(scriptFileName) ? "空" : scriptFileName) + "）");
            OnPropertyChanged(nameof(TaskNextRunText));
            return;
        }

        using CancellationTokenSource runCts = new();

        if (!_runningTasks.TryAdd(task.Id, runCts))
        {
            AppendLog(TaskLog, LogLevel.Warn, $"「{task.DisplayName}」上一次还在执行，本轮跳过");
            return;
        }

        // 状态徽标立刻变「执行中」，别等下一秒的 tick
        RefreshTaskStates(DateTime.Now);

        try
        {
            // 先记时间再执行：执行期间下次 tick 会因为 LastRunTime 已更新而不会重复触发
            task.LastRunTime = DateTime.Now;

            var scriptType = ScriptLibrary.TypeOf(scriptFileName);
            string typeText = TaskScriptTypeNames.Short(scriptType);

            AppendLog(TaskLog, LogLevel.Info,
                $"▶ 「{task.DisplayName}」{trigger} · {scriptFileName}（{typeText}）· 超时 {task.TimeoutSeconds}s");

            // 执行前体检：把注定失败的命令翻译成人话（不改脚本）。
            // 典型就是 timeout —— 后台执行没有键盘，它一定报「不支持输入重新定向」，
            // 而这句话对用户毫无意义，还会让任务以退出码 1 收场。
            if (scriptType == TaskScriptType.Batch)
            {
                foreach (string pitfall in _scriptLibrary.FindBatchPitfalls(scriptFileName))
                {
                    AppendLog(TaskLog, LogLevel.Warn, $"「{task.DisplayName}」{pitfall}");
                }
            }

            ScheduledTaskRunResult result = await ScheduledTaskRunner.RunAsync(
                _scriptLibrary.GetPath(scriptFileName), scriptType, task.TimeoutSeconds, runCts.Token);

            if (!string.IsNullOrWhiteSpace(result.StartupError))
            {
                task.LastResult = "启动失败";
                task.LastSucceeded = false;
                AppendLog(TaskLog, LogLevel.Error, $"「{task.DisplayName}」启动失败：{result.StartupError}");
            }
            else if (result.Stopped)
            {
                // 用户主动停的：不算失败，但也不写"成功"。状态回到“上次…”由 LastSucceeded 决定，
                // 这里刻意不动它 —— 手动中止不该把上一次的好结果改成失败。
                string summary = $"已手动停止 · {result.Elapsed.TotalSeconds:0.0}s";
                task.LastResult = summary;
                AppendLog(TaskLog, LogLevel.Warn, $"「{task.DisplayName}」{summary}");
                AppendScriptOutput(task, result.Output);
            }
            else
            {
                bool ok = !result.TimedOut && result.ExitCode == 0;

                string summary = result.TimedOut
                    ? $"超时 {Math.Max(ScheduledTask.TimeoutSecondsMin, task.TimeoutSeconds)}s 已终止"
                    : $"退出码 {result.ExitCode} · {result.Elapsed.TotalSeconds:0.0}s";

                task.LastResult = summary;
                task.LastSucceeded = ok;

                AppendLog(TaskLog,
                    result.TimedOut ? LogLevel.Warn : ok ? LogLevel.Success : LogLevel.Error,
                    $"「{task.DisplayName}」执行结束：{summary}");

                AppendScriptOutput(task, result.Output);
            }
        }
        catch (Exception ex)
        {
            task.LastResult = "异常";
            task.LastSucceeded = false;
            AppendLog(TaskLog, LogLevel.Error, $"「{task.DisplayName}」执行异常：{ex.Message}");
        }
        finally
        {
            _runningTasks.TryRemove(task.Id, out _);
            RefreshTaskStates(DateTime.Now);
            OnPropertyChanged(nameof(TaskNextRunText));

            // 记住 LastRunTime / LastResult，重启后间隔才接着算
            try
            {
                await SaveConfigAsync();
            }
            catch
            {
                // 存配置失败不该影响任务本身
            }
        }
    }

    /// <summary>把脚本输出按行塞进日志，最多 20 行 —— 有的脚本会吐几百行，全贴会把日志区冲掉。</summary>
    private const int MaxOutputLines = 20;

    private void AppendScriptOutput(ScheduledTask task, string output)
    {
        if (string.IsNullOrWhiteSpace(output)) return;

        string[] lines = output.Split(
            ['\r', '\n'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        int shown = Math.Min(lines.Length, MaxOutputLines);
        for (int i = 0; i < shown; i++)
        {
            AppendLog(TaskLog, LogLevel.Info, "   " + lines[i]);
        }

        if (lines.Length > shown)
        {
            AppendLog(TaskLog, LogLevel.Info, $"   … 输出还有 {lines.Length - shown} 行未显示");
        }
    }

    // ================= 命令 =================

    [RelayCommand]
    private void AddScheduledTask()
    {
        string id = DateTime.Now.ToString("yyyyMMddHHmmssfff");
        var task = new ScheduledTask
        {
            Id = id,
            Name = $"任务 {ScheduledTasks.Count + 1}",
            StartDate = DateTime.Today,
            TimeOfDay = DateTime.Now.ToString("HH:mm:ss"),
            Enabled = true,
            // 脚本库里已经有的话先预选第一个，省得用户以为新任务坏了
            ScriptFileName = SelectedScript?.FileName ?? ScriptFiles.FirstOrDefault()?.FileName ?? "",
        };

        ScheduledTasks.Add(task);
        SelectedTask = task;
        OnPropertyChanged(nameof(ScheduledTasksSummaryText));
        OnPropertyChanged(nameof(ScriptFilesSummaryText));

        AppendLog(TaskLog, LogLevel.Info,
            string.IsNullOrWhiteSpace(task.ScriptFileName)
                ? "已新建任务，先去「📄 脚本库」建个脚本，再回来选它"
                : $"已新建任务「{task.DisplayName}」，脚本预选为 {task.ScriptFileName}");

        _ = SaveConfigAsync();
    }

    [RelayCommand]
    private async Task SaveScheduledTaskAsync()
    {
        if (SelectedTask is null) return;

        SelectedTask.Name = string.IsNullOrWhiteSpace(SelectedTask.Name) ? "未命名任务" : SelectedTask.Name.Trim();

        try
        {
            SelectedTask.LastResult = "";

            await SaveConfigAsync();

            bool hasScript = _scriptLibrary.Exists(SelectedTask.ScriptFileName);

            if (hasScript)
            {
                AppendLog(TaskLog, LogLevel.Success,
                    $"已保存任务「{SelectedTask.DisplayName}」→ {SelectedTask.ScriptFileName}");
            }
            else
            {
                // 允许保存（用户可能正在分步配置），但必须说清楚它现在是跑不起来的
                AppendLog(TaskLog, LogLevel.Warn,
                    $"已保存任务「{SelectedTask.DisplayName}」，但它还没有可用的脚本文件，到点不会执行");
            }
        }
        catch (Exception ex)
        {
            AppendLog(TaskLog, LogLevel.Error, $"保存任务失败：{ex.Message}");
        }
    }

    [RelayCommand]
    private async Task RunScheduledTaskNowAsync()
    {
        if (SelectedTask is null) return;
        await ExecuteScheduledTaskAsync(SelectedTask, "手动执行");
    }

    // ================= 停止执行 =================

    /// <summary>
    /// 停掉某个正在跑的任务。找不到就是没在跑，安静返回 —— 界面上的停止按钮
    /// 是按"当时有没有在跑"显示的，点慢一步也属于正常情况，不值得报错。
    /// </summary>
    [RelayCommand]
    private void StopTask(ScheduledTask? task)
    {
        if (task is null) return;

        if (!_runningTasks.TryGetValue(task.Id, out CancellationTokenSource? cts))
        {
            return;
        }

        try
        {
            cts.Cancel();
            AppendLog(TaskLog, LogLevel.Warn, $"⏹ 正在停止「{task.DisplayName}」…");
        }
        catch (ObjectDisposedException)
        {
            // 刚好在收尾，已经没得停了
        }
    }

    /// <summary>停掉「详情面板里选中的那个」任务 —— 界面上第二个停止按钮走这里。</summary>
    [RelayCommand]
    private void StopSelectedTask() => StopTask(SelectedTask);

    /// <summary>
    /// 停掉全部正在执行的脚本。`pause` 卡住时最有用：不用再退整个程序。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanStopRunningTasks))]
    private void StopRunningTasks()
    {
        var running = _runningTasks.Keys.ToList();

        if (running.Count == 0)
        {
            AppendLog(TaskLog, LogLevel.Info, "当前没有正在执行的任务");
            return;
        }

        int requested = 0;

        foreach (string id in running)
        {
            if (!_runningTasks.TryGetValue(id, out CancellationTokenSource? cts)) continue;

            try
            {
                cts.Cancel();
                requested++;
            }
            catch (ObjectDisposedException)
            {
                // 同上
            }
        }

        AppendLog(TaskLog, LogLevel.Warn, $"⏹ 已请求停止 {requested} 个正在执行的任务");
    }

    private bool CanStopRunningTasks() => _runningTasks.Count > 0;

    /// <summary>日志区上面的说明文案。</summary>
    public string TaskSafetyNote =>
        "脚本以当前用户权限执行，请只放你信任的内容。脚本是 exe 同目录 scripts/ 下的实体文件，可随时手工运行或修改。";
}
