using System;
using System.Globalization;
using System.Text.Json.Serialization;
using MuAuto.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace MuAuto.Models;

/// <summary>定时任务能跑的脚本类型。</summary>
public enum TaskScriptType
{
    /// <summary>Windows PowerShell 5.1 脚本（.ps1）。</summary>
    PowerShell = 0,

    /// <summary>VBScript（.vbs），用 cscript 执行。</summary>
    Vbs = 1,

    /// <summary>批处理（新建为 .bat，识别时同时接受 .cmd），用 cmd.exe 执行。</summary>
    Batch = 2,
}

/// <summary>
/// 脚本类型的中文显示名。集中在这里，免得界面上"批处理"和"Batch"两种写法混着出现
/// （原来在 converter / ScriptEntry / 执行日志里各写了一份三元表达式，加第三种类型时必然漏改）。
/// </summary>
public static class TaskScriptTypeNames
{
    /// <summary>下拉框里的完整写法，带扩展名。</summary>
    public static string Full(TaskScriptType scriptType) => scriptType switch
    {
        TaskScriptType.PowerShell => "PowerShell (.ps1)",
        TaskScriptType.Vbs => "VBScript (.vbs)",
        TaskScriptType.Batch => "批处理 (.bat)",
        _ => scriptType.ToString(),
    };

    /// <summary>日志与列表里的短写法。</summary>
    public static string Short(TaskScriptType scriptType) => scriptType switch
    {
        TaskScriptType.PowerShell => "PowerShell",
        TaskScriptType.Vbs => "VBScript",
        TaskScriptType.Batch => "批处理",
        _ => scriptType.ToString(),
    };
}

/// <summary>任务的重复方式。</summary>
public enum TaskRepeatMode
{
    /// <summary>只在指定的日期时间跑一次。</summary>
    Once = 0,

    /// <summary>每天在指定时刻跑。</summary>
    Daily = 1,

    /// <summary>每周在指定星期几的时刻跑。</summary>
    Weekly = 2,

    /// <summary>每隔 N 分钟跑一次。</summary>
    Interval = 3,
}

/// <summary>
/// 任务当前处于什么状态。列表里每行显示一个，让"为什么它没跑"一眼可见 ——
/// 以前只有一句"不再运行"，看不出是没启用、没选脚本、还是错过了时间。
/// </summary>
public enum TaskRunState
{
    /// <summary>有下次运行时间，等着就行。</summary>
    Waiting = 0,

    /// <summary>正在执行。</summary>
    Running = 1,

    /// <summary>停用（Enabled = false）。</summary>
    Disabled = 2,

    /// <summary>没选脚本，或选的脚本文件已经不在了。</summary>
    MissingScript = 3,

    /// <summary>一次性任务已经跑过了。</summary>
    Completed = 4,

    /// <summary>一次性任务错过了执行时间，且超出补跑窗口。</summary>
    Expired = 5,

    /// <summary>上次执行失败（非 0 退出码 / 超时 / 启动失败 / 异常）。</summary>
    Failed = 6,
}

/// <summary>
/// 一个定时任务。
///
/// 任务只引用脚本，不持有脚本内容：<c>ScriptFileName</c> 指向 exe 同目录 <c>scripts/</c> 下的
/// 一个 .ps1 / .vbs 文件（脚本库），脚本的类型由扩展名决定。这样同一个脚本能被多个任务共用，
/// 改一次脚本所有引用它的任务都生效，也就不存在"配置里的内容"和"磁盘上的文件"两份真相。
///
/// 属性全部手写而不用 <c>[ObservableProperty]</c>：CommunityToolkit 生成的属性对
/// System.Text.Json 的源生成器不可见（它只分析语法树），会导致这些字段序列化时被整个丢掉。
/// </summary>
public class ScheduledTask : ObservableObject
{
    /// <summary>间隔分钟数下限。不能是 0：0 分钟等于"一直重跑"，脚本会被连环拉起来。</summary>
    public const int IntervalMinutesMin = 1;
    public const int IntervalMinutesMax = 100000;

    /// <summary>单次执行超时下限（秒）。太小会把正常脚本也按超时杀掉。</summary>
    public const int TimeoutSecondsMin = 5;
    public const int TimeoutSecondsMax = 86400;

    private string _id = "";
    private string _name = "新任务";
    private string _scriptFileName = "";
    private bool _isChecked;
    private TaskRepeatMode _repeatMode = TaskRepeatMode.Once;
    private DateTime _startDate = DateTime.Today;
    private bool _isStartDateTextInvalid;
    private string _timeOfDay = "09:00";
    private DayOfWeek _weekDay = DayOfWeek.Monday;
    private int _intervalMinutes = 60;
    private int _timeoutSeconds = 120;
    private bool _enabled;
    private DateTime? _lastRunTime;
    private string _lastResult = "";
    private bool? _lastSucceeded;

    [JsonPropertyName("id")]
    public string Id
    {
        get => _id;
        set => SetProperty(ref _id, value);
    }

    [JsonPropertyName("name")]
    public string Name
    {
        get => _name;
        set { if (SetProperty(ref _name, value)) OnPropertyChanged(nameof(DisplayName)); }
    }

    /// <summary>引用 scripts/ 下的哪个脚本（只存文件名，不含路径）。空表示还没选脚本。</summary>
    [JsonPropertyName("scriptFileName")]
    public string ScriptFileName
    {
        get => _scriptFileName;
        set => SetProperty(ref _scriptFileName, value);
    }

    [JsonPropertyName("repeatMode")]
    public TaskRepeatMode RepeatMode
    {
        get => _repeatMode;
        set { if (SetProperty(ref _repeatMode, value)) NotifyScheduleChanged(); }
    }

    /// <summary>起始日期。Once 表示唯一那次；其余模式表示"从这个日期之后才开始生效"。</summary>
    [JsonPropertyName("startDate")]
    public DateTime StartDate
    {
        get => _startDate;
        set
        {
            if (SetProperty(ref _startDate, value))
            {
                // 界面上的几个视图都要跟着走：整串文本、年/月/日三段、日历、以及"下次运行"提示
                OnPropertyChanged(nameof(StartDateText));
                NotifyDateParts();
                OnPropertyChanged(nameof(StartDateCalendar));
                IsStartDateTextInvalid = false;
                NotifyScheduleChanged();
            }
        }
    }

    /// <summary>
    /// 日期输入框绑定的文本，固定 <c>yyyy-MM-dd</c>。
    /// <para>
    /// 不用 Avalonia 的 <c>CalendarDatePicker</c>：它显示格式跟随区域设置，本项目开了
    /// <c>InvariantGlobalization</c> 后会变成美式 <c>03/05/2027</c>，日月谁在前看不出来。
    /// </para>
    /// <para>
    /// 解析失败时**不动** StartDate（任务继续按原日期跑），只把
    /// <see cref="IsStartDateTextInvalid"/> 置起来让输入框描红。
    /// </para>
    /// </summary>
    [JsonIgnore]
    public string StartDateText
    {
        get => ScheduledDateText.FormatDate(StartDate);
        set
        {
            if (!ScheduledDateText.TryParse(value, out DateTime parsed))
            {
                IsStartDateTextInvalid = true;
                return;
            }

            IsStartDateTextInvalid = false;

            if (StartDate != parsed)
            {
                StartDate = parsed;
            }
        }
    }

    /// <summary>输入框里那串日期是否解析失败（用来描红，不影响任务本身的日期）。</summary>
    [JsonIgnore]
    public bool IsStartDateTextInvalid
    {
        get => _isStartDateTextInvalid;
        private set => SetProperty(ref _isStartDateTextInvalid, value);
    }

    /// <summary>日期在界面上是"年 / 月 / 日"三个框，这里是三段各自绑定的文本。</summary>
    [JsonIgnore]
    public string StartYearText
    {
        get => StartDate.ToString("yyyy", CultureInfo.InvariantCulture);
        set => ApplyDatePart(0, value);
    }

    [JsonIgnore]
    public string StartMonthText
    {
        get => StartDate.ToString("MM", CultureInfo.InvariantCulture);
        set => ApplyDatePart(1, value);
    }

    [JsonIgnore]
    public string StartDayText
    {
        get => StartDate.ToString("dd", CultureInfo.InvariantCulture);
        set => ApplyDatePart(2, value);
    }

    /// <summary>
    /// 改年月日里的某一段：拼回一个日期；不合法（年份越界、2 月 31 日这种）就
    /// <b>不动</b>原日期，只把描红打开 —— 和以前整串手输的处理方式一致。
    /// </summary>
    private void ApplyDatePart(int index, string? raw)
    {
        if (!int.TryParse(raw?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
        {
            return;     // 空值或非数字：保持原日期，别把日抹成 0
        }

        int year = StartDate.Year;
        int month = StartDate.Month;
        int day = StartDate.Day;

        value = index switch
        {
            0 => Math.Clamp(value, 1, 9999),
            1 => Math.Clamp(value, 1, 12),
            _ => Math.Clamp(value, 1, 31),
        };

        (year, month, day) = index switch
        {
            0 => (value, month, day),
            1 => (year, value, day),
            _ => (year, month, value),
        };

        if (year < ScheduledDateText.MinYear || year > ScheduledDateText.MaxYear
            || day > DateTime.DaysInMonth(year, month))
        {
            IsStartDateTextInvalid = true;
            return;
        }

        IsStartDateTextInvalid = false;

        DateTime parsed = new(year, month, day);

        if (StartDate != parsed)
        {
            StartDate = parsed;
        }
        else
        {
            NotifyDateParts();
        }
    }

    private void NotifyDateParts()
    {
        OnPropertyChanged(nameof(StartYearText));
        OnPropertyChanged(nameof(StartMonthText));
        OnPropertyChanged(nameof(StartDayText));
    }

    /// <summary>
    /// 给日历（<c>Calendar.SelectedDate</c>，类型 <see cref="DateTime"/>?）用的代理。
    /// 清空时不改日期：日历取消选中不该把任务日期抹成 0001-01-01。
    /// </summary>
    [JsonIgnore]
    public DateTime? StartDateCalendar
    {
        get => StartDate;
        set
        {
            if (value is null) return;

            DateTime date = value.Value.Date;
            if (StartDate != date)
            {
                StartDate = date;
            }
        }
    }

    /// <summary>执行时刻，格式 "HH:mm:ss"（老配置里的 "HH:mm" 读进来照样能用）。Interval 模式只用它算首次时间。</summary>
    [JsonPropertyName("timeOfDay")]
    public string TimeOfDay
    {
        get => _timeOfDay;
        set
        {
            if (SetProperty(ref _timeOfDay, value))
            {
                OnPropertyChanged(nameof(TimeOfDayText));
                OnPropertyChanged(nameof(TimeHourText));
                OnPropertyChanged(nameof(TimeMinuteText));
                OnPropertyChanged(nameof(TimeSecondText));
                NotifyScheduleChanged();
            }
        }
    }

    /// <summary>
    /// 时间输入框绑定的文本，固定 <c>HH:mm:ss</c>。
    /// 掩码框保证敲进来的永远是合法的 <c>HH:mm:ss</c>，所以这里只在
    /// "外面塞进来一坨解析不了的东西"时才保持原值不动。
    /// </summary>
    [JsonIgnore]
    public string TimeOfDayText
    {
        get => ScheduledDateText.FormatTime(TimeOfDay);
        set
        {
            if (!ScheduledDateText.TryParseTime(value, out string normalized))
            {
                return;     // 解析不了就维持原时刻，别把任务时间抹成 09:00
            }

            if (!string.Equals(TimeOfDay, normalized, StringComparison.Ordinal))
            {
                TimeOfDay = normalized;
            }
            else
            {
                // 值没变也要通知一次：掩码框可能显示的是 "16:05"，需要被规范成 "16:05:00"
                OnPropertyChanged();
            }
        }
    }

    /// <summary>时间界面上是"时 / 分 / 秒"三个两位框，这里是三个框各自绑定的文本。</summary>
    [JsonIgnore]
    public string TimeHourText
    {
        get => GetTimeParts().Hour.ToString("00", CultureInfo.InvariantCulture);
        set => ApplyTimePart(0, value);
    }

    [JsonIgnore]
    public string TimeMinuteText
    {
        get => GetTimeParts().Minute.ToString("00", CultureInfo.InvariantCulture);
        set => ApplyTimePart(1, value);
    }

    [JsonIgnore]
    public string TimeSecondText
    {
        get => GetTimeParts().Second.ToString("00", CultureInfo.InvariantCulture);
        set => ApplyTimePart(2, value);
    }

    private (int Hour, int Minute, int Second) GetTimeParts()
    {
        TimeSpan span = ScheduledTaskSchedule.ParseTimeOfDay(TimeOfDay);
        return (span.Hours, span.Minutes, span.Seconds);
    }

    /// <summary>改某一段：夹到范围内后重新拼成 "HH:mm:ss"；空值或非数字保持原值不动。</summary>
    private void ApplyTimePart(int index, string? raw)
    {
        (int hour, int minute, int second) = GetTimeParts();
        int value = index switch { 0 => hour, 1 => minute, _ => second };

        if (int.TryParse(raw?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            value = Math.Clamp(parsed, 0, index == 0 ? 23 : 59);
        }

        (hour, minute, second) = index switch
        {
            0 => (value, minute, second),
            1 => (hour, value, second),
            _ => (hour, minute, value),
        };

        string text = $"{hour:00}:{minute:00}:{second:00}";

        if (!string.Equals(TimeOfDay, text, StringComparison.Ordinal))
        {
            TimeOfDay = text;
        }
        else
        {
            // 值没变（比如输 "5" 而本来就是 05）也要通知，让框里回填成 05
            OnPropertyChanged(index switch
            {
                0 => nameof(TimeHourText),
                1 => nameof(TimeMinuteText),
                _ => nameof(TimeSecondText),
            });
        }
    }

    /// <summary>Weekly 模式跑星期几。</summary>
    [JsonPropertyName("weekDay")]
    public DayOfWeek WeekDay
    {
        get => _weekDay;
        set { if (SetProperty(ref _weekDay, value)) NotifyScheduleChanged(); }
    }

    /// <summary>Interval 模式的间隔分钟数。</summary>
    [JsonPropertyName("intervalMinutes")]
    public int IntervalMinutes
    {
        get => _intervalMinutes;
        set
        {
            if (SetProperty(ref _intervalMinutes, value))
            {
                OnPropertyChanged(nameof(IntervalMinutesValue));
                NotifyScheduleChanged();
            }
        }
    }

    /// <summary>
    /// 给 NumericUpDown 用的代理属性：控件值类型是 decimal?，清空输入框会写 null，
    /// 直接绑 int 就是上次那个 "Could not convert '(null)' to System.Int32"。
    /// 回落值取 <see cref="IntervalMinutesMin"/> 而不是 0 —— 0 分钟的间隔会变成疯狂连跑。
    /// </summary>
    [JsonIgnore]
    public decimal? IntervalMinutesValue
    {
        get => IntervalMinutes;
        set => IntervalMinutes = value is null
            ? IntervalMinutesMin
            : (int)Math.Clamp(value.Value, IntervalMinutesMin, IntervalMinutesMax);
    }

    /// <summary>单次执行超时秒数，超时会被杀掉（脚本死循环不至于挂住调度器）。</summary>
    [JsonPropertyName("timeoutSeconds")]
    public int TimeoutSeconds
    {
        get => _timeoutSeconds;
        set
        {
            if (SetProperty(ref _timeoutSeconds, value))
            {
                OnPropertyChanged(nameof(TimeoutSecondsValue));
            }
        }
    }

    /// <summary>给 NumericUpDown 用的代理属性，理由同 <see cref="IntervalMinutesValue"/>。</summary>
    [JsonIgnore]
    public decimal? TimeoutSecondsValue
    {
        get => TimeoutSeconds;
        set => TimeoutSeconds = value is null
            ? TimeoutSecondsMin
            : (int)Math.Clamp(value.Value, TimeoutSecondsMin, TimeoutSecondsMax);
    }

    [JsonPropertyName("enabled")]
    public bool Enabled
    {
        get => _enabled;
        set { if (SetProperty(ref _enabled, value)) NotifyScheduleChanged(); }
    }

    [JsonPropertyName("lastRunTime")]
    public DateTime? LastRunTime
    {
        get => _lastRunTime;
        set => SetProperty(ref _lastRunTime, value);
    }

    /// <summary>上次执行结果摘要，例如 "退出码 0 · 1.2s"。</summary>
    [JsonPropertyName("lastResult")]
    public string LastResult
    {
        get => _lastResult;
        set { if (SetProperty(ref _lastResult, value)) OnPropertyChanged(nameof(SummaryText)); }
    }

    /// <summary>
    /// 上次执行是否成功（null = 从没跑过）。落盘，这样重启后还能显示"上次失败"。
    /// 不用 LastResult 的文本去反推 —— "退出码 0" 和 "退出码 1" 只差一个字符，判断太脆。
    /// </summary>
    [JsonPropertyName("lastSucceeded")]
    public bool? LastSucceeded
    {
        get => _lastSucceeded;
        set => SetProperty(ref _lastSucceeded, value);
    }

    // ===== 运行状态（由 MainViewModel 每秒刷新，不落盘） =====

    private TaskRunState _runState;

    [JsonIgnore]
    public TaskRunState RunState
    {
        get => _runState;
        private set
        {
            if (SetProperty(ref _runState, value))
            {
                OnPropertyChanged(nameof(StateText));
                OnPropertyChanged(nameof(IsRunning));
            }
        }
    }

    /// <summary>这个任务此刻是不是在跑。列表行里那个"⏹"按钮的显隐绑它。</summary>
    [JsonIgnore]
    public bool IsRunning => _runState == TaskRunState.Running;

    private string _stateHint = "";

    /// <summary>状态旁边的一句话补充，例如「下次 10:04」或「上次：退出码 1 · 0.3s」。</summary>
    [JsonIgnore]
    public string StateHint
    {
        get => _stateHint;
        private set => SetProperty(ref _stateHint, value);
    }

    /// <summary>列表里的状态徽标文字。</summary>
    [JsonIgnore]
    public string StateText => RunState switch
    {
        TaskRunState.Running => "▶ 执行中",
        TaskRunState.Disabled => "⏸ 已停用",
        TaskRunState.MissingScript => "⚠ 缺少脚本",
        TaskRunState.Expired => "⌛ 已过期",
        TaskRunState.Completed => "✓ 已完成",
        TaskRunState.Failed => "✕ 上次失败",
        _ => "◷ 待执行",
    };

    /// <summary>
    /// 重算状态。只在状态或提示真的变了的时候才发通知 ——
    /// 这个每秒调一次，无脑 OnPropertyChanged 会让整个任务列表每秒重绘。
    /// </summary>
    public void RefreshRunState(DateTime now, bool isRunning)
    {
        TaskRunState next = ComputeRunState(now, isRunning);

        if (next != _runState)
        {
            RunState = next;
        }

        string hint = BuildStateHint(now, next);
        if (!string.Equals(hint, _stateHint, StringComparison.Ordinal))
        {
            StateHint = hint;
        }
    }

    private TaskRunState ComputeRunState(DateTime now, bool isRunning)
    {
        // 执行中最优先：这时候别的状态都不重要
        if (isRunning) return TaskRunState.Running;

        if (!Enabled) return TaskRunState.Disabled;

        if (string.IsNullOrWhiteSpace(ScriptFileName)) return TaskRunState.MissingScript;

        // 一次性任务：跑过就是完成；没跑过但要等到超出补跑窗口才算过期
        if (RepeatMode == TaskRepeatMode.Once)
        {
            if (LastRunTime is not null) return TaskRunState.Completed;

            DateTime at = StartDate.Date + ScheduledTaskSchedule.ParseTimeOfDay(TimeOfDay);
            if (at <= now && now - at > ScheduledTaskSchedule.MissedGracePeriod)
            {
                return TaskRunState.Expired;
            }
        }

        if (LastSucceeded == false) return TaskRunState.Failed;

        return TaskRunState.Waiting;
    }

    private string BuildStateHint(DateTime now, TaskRunState state) => state switch
    {
        TaskRunState.Running => "正在执行脚本…",
        TaskRunState.Disabled => "勾选「启用这个任务」后才会运行",
        TaskRunState.MissingScript => string.IsNullOrWhiteSpace(ScriptFileName)
            ? "还没选脚本文件"
            : "脚本文件已不在脚本库里",
        TaskRunState.Expired => "错过执行时间超过 24 小时，不会再自动运行",
        TaskRunState.Completed => LastRunTime is DateTime done
            ? $"已于 {done:MM-dd HH:mm} 执行"
            : "已执行",
        TaskRunState.Failed => string.IsNullOrWhiteSpace(LastResult) ? "上次执行失败" : "上次：" + LastResult,
        _ => "下次 " + ScheduledTaskSchedule.DescribeNextRun(this, now),
    };

    /// <summary>列表里显示的名字：没填名字时给个占位，避免一行空白。</summary>
    /// <summary>列表里的勾选状态（只用于批量管理，不写进配置文件）。</summary>
    [JsonIgnore]
    public bool IsChecked
    {
        get => _isChecked;
        set => SetProperty(ref _isChecked, value);
    }

    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? "(未命名任务)" : Name;

    /// <summary>界面上给任务行显示的副标题。</summary>
    [JsonIgnore]
    public string SummaryText
    {
        get
        {
            string time = ScheduledDateText.FormatTime(TimeOfDay);

            string when = RepeatMode switch
            {
                TaskRepeatMode.Once => $"一次性 · {StartDate:yyyy-MM-dd} {time}",
                TaskRepeatMode.Daily => $"每天 {time}",
                TaskRepeatMode.Weekly => $"每周{ScheduledTask.WeekDayText(WeekDay)} {time}",
                TaskRepeatMode.Interval => $"每 {IntervalMinutes} 分钟",
                _ => "",
            };

            string script = string.IsNullOrWhiteSpace(ScriptFileName) ? "(未选脚本)" : ScriptFileName;
            string tail = string.IsNullOrWhiteSpace(LastResult) ? "尚未执行" : LastResult;

            return $"{when} · {script} · {tail}";
        }
    }

    private void NotifyScheduleChanged()
    {
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(NeedsOnce));
        OnPropertyChanged(nameof(NeedsWeekly));
        OnPropertyChanged(nameof(NeedsInterval));
        OnPropertyChanged(nameof(NeedsTimeOfDay));
    }

    /// <summary>这些是给界面做显隐用的：一次性 / 每周 / 间隔各有专属设置项。</summary>
    [JsonIgnore]
    public bool NeedsOnce => RepeatMode == TaskRepeatMode.Once;

    [JsonIgnore]
    public bool NeedsWeekly => RepeatMode == TaskRepeatMode.Weekly;

    [JsonIgnore]
    public bool NeedsInterval => RepeatMode == TaskRepeatMode.Interval;

    [JsonIgnore]
    public bool NeedsTimeOfDay => RepeatMode != TaskRepeatMode.Interval;

    public static string WeekDayText(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "一",
        DayOfWeek.Tuesday => "二",
        DayOfWeek.Wednesday => "三",
        DayOfWeek.Thursday => "四",
        DayOfWeek.Friday => "五",
        DayOfWeek.Saturday => "六",
        _ => "日",
    };
}
