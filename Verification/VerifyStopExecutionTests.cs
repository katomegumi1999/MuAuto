using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace MuAuto;

// 内置自检（--verify）的一部分，按测试域拆分；入口见 Program.RunVerificationTests。
sealed partial class Program
{
    private static void Verify39StuckAndStop()
    {
        // 39. 脚本卡住不回 + "停止执行"
        //     用户报"执行时一直显示正在执行"，脚本里带 pause。
        //     两个根因叠在一起：
        //     ① stdin 没重定向 —— pause / Read-Host 等一个永远不会有人敲的键盘；
        //     ② 超时后 Kill 杀不掉 conhost，重定向的管道永不 EOF —— 此时再 await 输出读取
        //        就永久挂住，连 finally 都进不去，任务从"执行中"再也回不来。
        //     这里把三条出路都跑一遍：正常跑完 / 超时被杀 / 用户点停止。
        //     附带验界面：三个停止按钮真的存在、行内按钮只在该任务在跑时出现。
        {
            string stopDir = Path.Combine(Path.GetTempPath(), "muauto_stop_" + Guid.NewGuid().ToString("N")[..8]);

            try
            {
                var stopLibrary = new Services.ScriptLibrary(stopDir);

                // ---- ① pause 不再卡住 ----
                //     脚本里不写 chcp：.bat 是 GBK，936 全程不需要切代码页（切了会错位）。
                Models.ScriptEntry pauseEntry = stopLibrary.Create(
                    "带暂停", Models.TaskScriptType.Batch,
                    "@echo off" + "\r\n"
                    + "echo 暂停前输出" + "\r\n"
                    + "pause" + "\r\n"
                    + "echo 暂停后输出" + "\r\n"
                    + "exit /b 0");

                var pauseRun = Task.Run(() => Services.ScheduledTaskRunner.RunAsync(
                        stopLibrary.GetPath(pauseEntry.FileName),
                        Models.TaskScriptType.Batch,
                        20,
                        CancellationToken.None))
                    .GetAwaiter().GetResult();

                if (pauseRun.StartupError.Length > 0)
                {
                    throw new Exception($"带 pause 的批处理启动失败：{pauseRun.StartupError}");
                }

                if (pauseRun.TimedOut)
                {
                    throw new Exception("带 pause 的脚本跑到超时了 —— stdin 没有重定向并关闭，pause 在等键盘");
                }

                if (pauseRun.ExitCode != 0)
                {
                    throw new Exception($"带 pause 的脚本退出码应是 0，实际 {pauseRun.ExitCode}");
                }

                if (!pauseRun.Output.Contains("暂停后输出", StringComparison.Ordinal))
                {
                    throw new Exception(
                        "pause 之后的语句没有执行，脚本被卡在 pause 上。"
                        + $"实际输出：\"{pauseRun.Output.Trim()}\"");
                }

                // ---- ② 超时真的杀得掉，而且不会卡在等管道 EOF 上 ----
                Models.ScriptEntry hangEntry = stopLibrary.Create(
                    "卡久一点", Models.TaskScriptType.Batch,
                    "@echo off" + "\r\n"
                    + "echo 开始长时间运行" + "\r\n"
                    + "ping -n 30 127.0.0.1 >nul" + "\r\n"
                    + "echo 不该到这里" + "\r\n"
                    + "exit /b 0");

                var hangWatch = System.Diagnostics.Stopwatch.StartNew();
                var hangRun = Task.Run(() => Services.ScheduledTaskRunner.RunAsync(
                        stopLibrary.GetPath(hangEntry.FileName),
                        Models.TaskScriptType.Batch,
                        Models.ScheduledTask.TimeoutSecondsMin,
                        CancellationToken.None))
                    .GetAwaiter().GetResult();
                hangWatch.Stop();

                if (!hangRun.TimedOut)
                {
                    throw new Exception($"超时 {Models.ScheduledTask.TimeoutSecondsMin}s 的脚本没有被判定为超时");
                }

                if (hangRun.Output.Contains("不该到这里", StringComparison.Ordinal))
                {
                    throw new Exception("超时的脚本居然跑完了后面的语句");
                }

                // 关键：超时之后必须尽快返回。以前这里会永久挂住（等一个永不 EOF 的管道），
                // 所以这条断言实质是在守"读输出有上限时间"这件事。
                if (hangWatch.Elapsed > TimeSpan.FromSeconds(20))
                {
                    throw new Exception(
                        $"脚本超时被杀之后，执行方法又花了 {hangWatch.Elapsed.TotalSeconds:0.0}s 才返回 —— " +
                        "输出读取没有上限，卡在等管道 EOF 上了");
                }

                // ---- ③ 点「停止」能中断（与超时是两条不同的路）----
                using (var stopCts = new CancellationTokenSource())
                {
                    var cancelWatch = System.Diagnostics.Stopwatch.StartNew();
                    Task<Services.ScheduledTaskRunResult> cancelTask = Task.Run(() =>
                        Services.ScheduledTaskRunner.RunAsync(
                            stopLibrary.GetPath(hangEntry.FileName),
                            Models.TaskScriptType.Batch,
                            120,
                            stopCts.Token));

                    stopCts.CancelAfter(800);

                    var cancelRun = cancelTask.GetAwaiter().GetResult();
                    cancelWatch.Stop();

                    if (!cancelRun.Stopped)
                    {
                        throw new Exception("取消令牌触发了，但执行结果没有标记为「已停止」");
                    }

                    if (cancelRun.TimedOut)
                    {
                        throw new Exception("手动停止被误判成了超时");
                    }

                    if (cancelWatch.Elapsed > TimeSpan.FromSeconds(15))
                    {
                        throw new Exception(
                            $"停止请求发出后又过了 {cancelWatch.Elapsed.TotalSeconds:0.0}s 才返回，中断不够及时");
                    }
                }
            }
            finally
            {
                try
                {
                    if (Directory.Exists(stopDir)) Directory.Delete(stopDir, recursive: true);
                }
                catch
                {
                    // 临时目录删不掉不影响验证结论
                }
            }

            // ---- 界面：三个停止按钮都在 ----
            ViewModels.MainViewModel? stopVm = null;

            try
            {
                stopVm = new ViewModels.MainViewModel();

                if (stopVm.IsAnyTaskRunning)
                {
                    throw new Exception("还没跑任何任务，IsAnyTaskRunning 却是 true");
                }

                if (stopVm.StopRunningTasksCommand.CanExecute(null))
                {
                    throw new Exception("没有任务在跑时「停止全部执行」应该是不可用的");
                }

                var stopWindow = new Views.MainWindow { DataContext = stopVm };

                var stopAllButton = stopWindow.FindControl<Button>("StopAllTasksButton");
                if (stopAllButton is null)
                {
                    throw new Exception("任务列表下面没有「停止全部执行」按钮");
                }

                if (stopAllButton.Command is null)
                {
                    throw new Exception("「停止全部执行」按钮没有绑上命令");
                }

                // 常驻显示、按状态置灰：隐藏起来用户会以为这个功能不存在
                if (!stopAllButton.IsVisible)
                {
                    throw new Exception("「停止全部执行」按钮被藏起来了，没任务在跑时也应该看得见（置灰即可）");
                }

                if (stopWindow.FindControl<Button>("StopSelectedTaskButton") is null)
                {
                    throw new Exception("任务详情里没有「停止」按钮");
                }

                // 行内停止按钮：只在该行真的在跑时出现
                var stopList = stopWindow.FindControl<ListBox>("TaskListBox");
                if (stopList?.ItemTemplate is null)
                {
                    throw new Exception("任务列表没有 ItemTemplate，行内停止按钮不存在");
                }

                var rowTask = new Models.ScheduledTask
                {
                    Name = "停止按钮自检",
                    Enabled = true,
                    RepeatMode = Models.TaskRepeatMode.Daily,
                    TimeOfDay = "10:00:00",
                    StartDate = new DateTime(2026, 11, 1),
                    ScriptFileName = "x.ps1",
                };

                var stopRowHost = new Window { Width = 520, Height = 220, DataContext = stopVm };
                Control stopRow = stopList.ItemTemplate.Build(rowTask) as Control
                    ?? throw new Exception("任务行模板没有产出控件");
                stopRow.DataContext = rowTask;
                stopRowHost.Content = stopRow;
                stopRowHost.Show();

                Button? rowStopButton = Avalonia.LogicalTree.LogicalExtensions
                    .GetLogicalDescendants(stopRow)
                    .OfType<Button>()
                    .FirstOrDefault(static button => string.Equals(button.Content as string, "⏹", StringComparison.Ordinal));

                if (rowStopButton is null)
                {
                    throw new Exception("任务行里没有行内停止按钮（⏹）");
                }

                if (rowStopButton.IsVisible)
                {
                    throw new Exception("任务没在跑，行内停止按钮不该显示");
                }

                rowTask.RefreshRunState(new DateTime(2026, 11, 12, 10, 0, 0), isRunning: true);

                if (!rowStopButton.IsVisible)
                {
                    throw new Exception("任务进入「执行中」后，行内停止按钮没有出现");
                }

                // 按钮得真能拿到命令：模板里走的是 $parent[Window].DataContext，
                // 宿主窗口给了同样的 DataContext，绑不上就说明 XAML 那串路径写错了
                if (rowStopButton.Command is null)
                {
                    throw new Exception("行内停止按钮没有绑上命令（$parent[Window] 那条绑定可能写错了）");
                }

                if (!ReferenceEquals(rowStopButton.CommandParameter, rowTask))
                {
                    throw new Exception("行内停止按钮的命令参数不是当前这一行的任务");
                }

                stopRowHost.Close();
            }
            finally
            {
                stopVm?.Dispose();
            }

            Console.WriteLine("[Verification] 39. 脚本卡住与停止执行（pause 读到 EOF 继续 / 超时被杀并限时返回 / 取消令牌中断 / 停止全部·行内·详情三个按钮 / 行内按钮只在执行中出现）通过。");
        }

        Console.WriteLine("[Verification] ALL TESTS PASSED SUCCESSFULLY!");
    }

}
