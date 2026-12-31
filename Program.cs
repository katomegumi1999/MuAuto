using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace MuAuto;

sealed partial class Program
{
    private const string MutexName = @"Local\MuAuto_SingleInstance_Mutex_99F604E7";
    private const string EventName = @"Local\MuAuto_Wakeup_Event_99F604E7";

    private static Mutex? _singleInstanceMutex;
    private static EventWaitHandle? _wakeupEvent;

    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        // 注册全局未捕获异常日志
        AppDomain.CurrentDomain.UnhandledException += (s, e) =>
        {
            LogFatalCrash(e.ExceptionObject as Exception, "AppDomain.CurrentDomain.UnhandledException");
        };

        TaskScheduler.UnobservedTaskException += (s, e) =>
        {
            LogFatalCrash(e.Exception, "TaskScheduler.UnobservedTaskException");
            e.SetObserved();
        };

        try
        {
            RunApplication(args);
        }
        catch (Exception ex)
        {
            LogFatalCrash(ex, "Program.Main");
        }
    }

    private static void RunApplication(string[] args)
    {
        // Enforce Windows PerMonitorV2 DPI awareness so coordinates are true physical pixels in Remote Desktop & scaled displays
        try
        {
            Windows.NativeMethods.SetProcessDpiAwarenessContext(Windows.NativeMethods.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        }
        catch
        {
            // Silently continue on older Windows versions
        }

        if (args.Length > 0 && args[0] == "--verify")
        {
            // 自检失败必须能被脚本/CI 判出来：弹模态框会卡住进程，退化成 0 又会让
            // "看起来通过"。所以这里自己兜异常，打日志 + 置退出码。
            try
            {
                RunVerificationTests();
            }
            catch (Exception ex)
            {
                Console.WriteLine();
                Console.WriteLine("[Verification] FAILED: " + ex.Message);
                Console.WriteLine(ex.StackTrace);
                LogFatalCrash(ex, "Program.RunVerificationTests", showMessageBox: false);
                Environment.ExitCode = 1;
            }

            return;
        }

        bool isNewInstance;
        try
        {
            _singleInstanceMutex = new Mutex(true, MutexName, out isNewInstance);
        }
        catch (AbandonedMutexException)
        {
            isNewInstance = true;
        }

        if (!isNewInstance)
        {
            // Another instance is already running; wake it up and exit silently
            try
            {
                if (EventWaitHandle.TryOpenExisting(EventName, out var wakeEvent))
                {
                    wakeEvent.Set();
                    wakeEvent.Dispose();
                }
            }
            catch
            {
            }
            return;
        }

        try
        {
            _wakeupEvent = new EventWaitHandle(false, EventResetMode.AutoReset, EventName);
            StartWakeupListener();
        }
        catch
        {
        }

        try
        {
            BuildAvaloniaApp()
                .StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            try
            {
                _wakeupEvent?.Dispose();
            }
            catch
            {
            }

            if (_singleInstanceMutex != null)
            {
                try
                {
                    _singleInstanceMutex.ReleaseMutex();
                }
                catch
                {
                }
                _singleInstanceMutex.Dispose();
            }
        }
    }

    public static void LogFatalCrash(Exception? ex, string source) => LogFatalCrash(ex, source, showMessageBox: true);

    /// <summary>
    /// 记录致命错误。showMessageBox = false 时只写 crash.log 不弹窗 ——
    /// --verify 自检必须走这条路：弹一个模态框会让脚本/CI 永久卡住，
    /// 这就是"自检失败却看起来像在跑"的原因（用 45 秒超时跑一遍才发现的）。
    /// </summary>
    public static void LogFatalCrash(Exception? ex, string source, bool showMessageBox)
    {
        try
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory ?? AppContext.BaseDirectory;
            string logPath = Path.Combine(baseDir, "crash.log");
            string time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
            string errorDetails = $"[{time}] [FATAL] Source: {source}\r\nException: {ex?.GetType().FullName}: {ex?.Message}\r\nStackTrace:\r\n{ex?.StackTrace}\r\n";
            if (ex?.InnerException != null)
            {
                errorDetails += $"InnerException: {ex.InnerException.GetType().FullName}: {ex.InnerException.Message}\r\nStackTrace:\r\n{ex.InnerException.StackTrace}\r\n";
            }
            errorDetails += new string('-', 80) + "\r\n";

            File.AppendAllText(logPath, errorDetails);

            if (!showMessageBox)
            {
                return;
            }

            string userMsg = $"MuAuto 遇到致命错误，无法启动或继续运行：\r\n\r\n" +
                             $"{ex?.GetType().Name}: {ex?.Message}\r\n\r\n" +
                             $"详细错误日志已记录至：\r\n{logPath}";
            Windows.NativeMethods.MessageBox(IntPtr.Zero, userMsg, "MuAuto 启动/运行错误", Windows.NativeMethods.MB_OK | Windows.NativeMethods.MB_ICONERROR);
        }
        catch
        {
        }
    }

    private static void StartWakeupListener()
    {
        var thread = new Thread(() =>
        {
            while (_wakeupEvent != null)
            {
                try
                {
                    if (_wakeupEvent.WaitOne())
                    {
                        Dispatcher.UIThread.Post(() =>
                        {
                            App.WakeupExistingInstance();
                        });
                    }
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch
                {
                    break;
                }
            }
        })
        {
            IsBackground = true,
            Name = "MuAuto_WakeupListener"
        };
        thread.Start();
    }

    /// <summary>
    /// 运行内置自检（--verify）。各分段测试位于 Verification/ 目录下的 partial Program 文件。
    /// </summary>
    private static void RunVerificationTests()
    {
        Console.WriteLine("[Verification] Starting MuAuto self-verification tests...");

        Verify01HotkeyParser();
        Verify02TrajectoryGenerators();
        Verify03JsonSerialization();
        Verify04AppConfigSerialization();
        Verify05SingleInstanceMutex();
        Verify06AutoClickerConfig();
        Verify07NativeHotkeyParser();
        Verify08AppXamlPrecompilation();
        Verify09ThemeAndXamlTree();
        Verify10EndpointJitter();
        Verify11PauseGateAndFloatingPanel();
        Verify12PauseGateBlocksExecution();
        Verify13HotkeyFormatter();
        Verify14RecordingTimestamp();
        Verify15RecordingCleanupConfig();
        Verify16StartupDiagnostics();
        Verify17UiStructureAndMacroPanel();
        Verify18LoopProgressLog();
        Verify19DropPointFormat();
        Verify20DelayRecordPlayback();
        Verify21ResponsiveLayout();
        Verify22ScheduledTaskTiming();
        Verify23ScheduledTaskComboBinding();
        Verify24ControlBindingTypes();
        Verify25RealWindowTaskBinding();
        Verify26DateTextParsing();
        Verify27ScriptLibrary();
        Verify28TaskScriptDecoupling();
        Verify29ScriptLibraryUiStructure();
        Verify30CheckManagement();
        Verify31ScriptLibraryScrollAndFont();
        Verify32MaskedDateTimeInput();
        Verify33AboutPage();
        Verify34TimeThreeBoxes();
        Verify35DateThreeBoxes();
        Verify36MinimalProcessMode();
        Verify37BatchScript();
        Verify38ScheduledTaskDueAndState();
        Verify39StuckAndStop();
        Verify40AutoStartAndAdaptiveWindowSize();

        Console.WriteLine("[Verification] ALL TESTS PASSED SUCCESSFULLY!");
    }


    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
