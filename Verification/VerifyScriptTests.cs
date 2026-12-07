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
    private static void Verify27ScriptLibrary()
    {
        // 27. 脚本库：脚本＝文件。新建/重名去冲突/改名换编码/删除/扫盘
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "muauto_scripts_" + Guid.NewGuid().ToString("N")[..8]);

            try
            {
                var library = new Services.ScriptLibrary(tempDir);

                // 目录还不存在时扫盘应当返回空列表，而不是抛异常
                if (library.Scan().Count != 0)
                {
                    throw new Exception("空目录扫出来应该有 0 个脚本");
                }

                const string psSource = "# 中文注释" + "\nWrite-Output 'hi'";
                Models.ScriptEntry first = library.Create("每日备份", Models.TaskScriptType.PowerShell, psSource);

                if (first.FileName != "每日备份.ps1")
                {
                    throw new Exception($"脚本文件名不对: {first.FileName}");
                }

                if (library.ReadContent(first.FileName) != psSource)
                {
                    throw new Exception("脚本内容读回来不一致");
                }

                // 重名自动加后缀，不能覆盖别人的脚本
                Models.ScriptEntry second = library.Create("每日备份", Models.TaskScriptType.PowerShell, "");

                if (second.FileName != "每日备份 (2).ps1")
                {
                    throw new Exception($"重名去冲突失败: {second.FileName}");
                }

                // 非法字符要被换掉，否则 File.WriteAllText 会直接抛
                Models.ScriptEntry messy = library.Create("a/b:c*?", Models.TaskScriptType.PowerShell, "");

                if (messy.FileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                {
                    throw new Exception($"脚本名里还有非法字符: {messy.FileName}");
                }

                if (library.Scan().Count != 3)
                {
                    throw new Exception($"应扫出 3 个脚本，实际 {library.Scan().Count}");
                }

                // 改名 + 换类型：扩展名要变、内容要按新编码重写、旧文件不能留
                string renamed = library.Rename(first.FileName, "改名后", Models.TaskScriptType.Vbs);

                if (renamed != "改名后.vbs")
                {
                    throw new Exception($"改名结果不对: {renamed}");
                }

                if (library.Exists(first.FileName))
                {
                    throw new Exception("改名后旧文件还在");
                }

                if (library.ReadContent(renamed) != psSource)
                {
                    throw new Exception("改名后内容变了");
                }

                byte[] vbsBytes = File.ReadAllBytes(library.GetPath(renamed));

                if (vbsBytes.Length < 2 || vbsBytes[0] != 0xFF || vbsBytes[1] != 0xFE)
                {
                    throw new Exception("改成 .vbs 后没有按 UTF-16 LE BOM 重写，WSH 会读成乱码");
                }

                // 扩展名与类型判定
                if (Services.ScriptLibrary.TypeOf("x.VBS") != Models.TaskScriptType.Vbs
                    || Services.ScriptLibrary.IsScriptFile("x.txt")
                    || !Services.ScriptLibrary.IsScriptFile("x.ps1"))
                {
                    throw new Exception("扩展名判定有问题");
                }

                // 删除
                library.Delete(second.FileName);

                if (library.Exists(second.FileName) || library.Scan().Count != 2)
                {
                    throw new Exception("删除脚本后扫盘数量不对");
                }
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
                }
                catch
                {
                    // 临时目录删不掉不影响验证结论
                }
            }

            Console.WriteLine("[Verification] 27. 脚本库（新建/重名去冲突/改名换编码/删除/扫盘）通过。");
        }
    }

    private static void Verify28TaskScriptDecoupling()
    {
        // 28. 任务与脚本解耦：任务只引用文件名，同一个脚本可被多个任务共用
        {
            var vm = new ViewModels.MainViewModel();
            var library = new Services.ScriptLibrary(vm.ScriptsDirectoryPath);
            var preexisting = library.Scan()
                .Select(static entry => entry.FileName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            try
            {
                Models.ScriptEntry shared = library.Create("解耦测试脚本", Models.TaskScriptType.PowerShell, "Write-Output 1");
                vm.RefreshScriptListCommand.Execute(null);

                if (!vm.ScriptFiles.Any(entry => entry.FileName == shared.FileName))
                {
                    throw new Exception("新建的脚本没有出现在脚本库里");
                }

                var taskA = new Models.ScheduledTask { Id = "decoupleA", Name = "任务 A", ScriptFileName = shared.FileName };
                var taskB = new Models.ScheduledTask { Id = "decoupleB", Name = "任务 B", ScriptFileName = shared.FileName };
                vm.ScheduledTasks.Add(taskA);
                vm.ScheduledTasks.Add(taskB);

                vm.SelectedTask = taskA;
                if (vm.SelectedTaskScript?.FileName != shared.FileName)
                {
                    throw new Exception("任务 A 没解析出它引用的脚本");
                }

                vm.SelectedTask = taskB;
                if (vm.SelectedTaskScript?.FileName != shared.FileName)
                {
                    throw new Exception("同一个脚本不能被两个任务共用");
                }

                // 还被引用时不允许删除（没勾选时会退化成删当前选中项）
                vm.SelectedScript = vm.ScriptFiles.First(entry => entry.FileName == shared.FileName);
                vm.DeleteCheckedScriptsCommand.Execute(null);

                if (!library.Exists(shared.FileName))
                {
                    throw new Exception("被任务引用的脚本被删掉了");
                }

                // 换脚本＝只改引用，不动任何文件内容
                Models.ScriptEntry other = library.Create("另一个脚本", Models.TaskScriptType.PowerShell, "Write-Output 2");
                vm.RefreshScriptListCommand.Execute(null);

                vm.SelectedTask = taskA;
                vm.SelectedTaskScript = vm.ScriptFiles.First(entry => entry.FileName == other.FileName);

                if (taskA.ScriptFileName != other.FileName)
                {
                    throw new Exception("换脚本后任务的引用没更新");
                }

                if (!library.Exists(shared.FileName) || !library.Exists(other.FileName))
                {
                    throw new Exception("换引用不该动到磁盘上的任何一个脚本文件");
                }

                if (taskB.ScriptFileName != shared.FileName)
                {
                    throw new Exception("改 A 的引用不该影响 B");
                }
            }
            finally
            {
                // 只清理本测试造出来的文件，用户原有的脚本一根手指都不碰
                foreach (Models.ScriptEntry entry in library.Scan())
                {
                    if (!preexisting.Contains(entry.FileName))
                    {
                        library.Delete(entry.FileName);
                    }
                }

                vm.Dispose();
            }

            Console.WriteLine("[Verification] 28. 任务与脚本解耦（引用解析 / 多任务共用 / 被引用禁删 / 换引用不动文件）通过。");
        }
    }

    private static void Verify29ScriptLibraryUiStructure()
    {
        // 29. 脚本库页的界面结构：页签位置、列表/日志/保存按钮都得在，任务页要有脚本下拉
        {
            var scriptWindow = new Views.MainWindow();
            ViewModels.MainViewModel? scriptVm = null;

            try
            {
                scriptVm = new ViewModels.MainViewModel();
                scriptWindow.DataContext = scriptVm;

                var tabControl = Avalonia.LogicalTree.LogicalExtensions
                    .GetLogicalDescendants(scriptWindow)
                    .OfType<TabControl>()
                    .FirstOrDefault();

                if (tabControl is null)
                {
                    throw new Exception("窗口里没有 TabControl");
                }

                if (tabControl.ItemCount != 6)
                {
                    throw new Exception($"应有 6 个页签（宏录制/连点器/系统设置/脚本库/定时任务/关于），实际 {tabControl.ItemCount}");
                }

                // 脚本库必须排在定时任务前面：对应"先建脚本、再配任务"的操作顺序
                if (ViewModels.MainViewModel.ScriptsTabIndex != 3)
                {
                    throw new Exception("脚本库页签下标应为 3（在定时任务之前）");
                }

                var tabItems = Avalonia.LogicalTree.LogicalExtensions
                    .GetLogicalDescendants(tabControl)
                    .OfType<TabItem>()
                    .ToList();

                if (tabItems.Count != 6
                    || tabItems[ViewModels.MainViewModel.ScriptsTabIndex].Header?.ToString() is not string header
                    || !header.Contains("脚本库", StringComparison.Ordinal))
                {
                    throw new Exception("第 4 个页签不是「📄 脚本库」");
                }

                foreach (string requiredName in new[] { "ScriptListBox", "ScriptLogScroll", "ScriptSaveButton", "TaskEditScriptButton" })
                {
                    if (scriptWindow.FindControl<Control>(requiredName) is null)
                    {
                        throw new Exception($"缺少控件 {requiredName}");
                    }
                }

                var scriptBox = scriptWindow.FindControl<ComboBox>("TaskScriptComboBox");

                if (scriptBox is null)
                {
                    throw new Exception("任务页缺少脚本下拉 TaskScriptComboBox");
                }

                if (!ReferenceEquals(scriptBox.ItemsSource, scriptVm.ScriptFiles))
                {
                    throw new Exception("任务页的脚本下拉没有绑定到脚本库（ScriptFiles）");
                }

                if (!scriptVm.ScriptFilesSummaryText.Contains("脚本", StringComparison.Ordinal))
                {
                    throw new Exception("脚本数量文案缺失");
                }
            }
            finally
            {
                // 同样不 Close：OnClosing 会 SaveConfigAsync
                scriptVm?.Dispose();
            }

            Console.WriteLine("[Verification] 29. 脚本库界面（6 个页签 / 脚本库在任务前 / 列表·日志·保存按钮 / 任务页脚本下拉）通过。");
        }
    }

    private static void Verify30CheckManagement()
    {
        // 30. 勾选管理与批量删除 + 脚本库页可滚动
        //     用户报的两个问题：脚本库页底下被裁掉（没有 ScrollViewer）、删不掉脚本。
        {
            var vm = new ViewModels.MainViewModel();
            var library = new Services.ScriptLibrary(vm.ScriptsDirectoryPath);
            var preexisting = library.Scan()
                .Select(static entry => entry.FileName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            try
            {
                // ---- 勾选三态 ----
                Models.ScriptEntry s1 = library.Create("批量删除 A", Models.TaskScriptType.PowerShell, "");
                Models.ScriptEntry s2 = library.Create("批量删除 B", Models.TaskScriptType.PowerShell, "");
                Models.ScriptEntry s3 = library.Create("批量删除 C", Models.TaskScriptType.PowerShell, "");
                vm.RefreshScriptListCommand.Execute(null);

                if (vm.AllScriptsChecked != false)
                {
                    throw new Exception("一个都没勾时全选框应为 false");
                }

                vm.AllScriptsChecked = true;

                if (vm.AllScriptsChecked != true || vm.ScriptFiles.Any(entry => !entry.IsChecked))
                {
                    throw new Exception("全选没有把每一项都勾上");
                }

                vm.ScriptFiles[0].IsChecked = false;

                if (vm.AllScriptsChecked is not null)
                {
                    throw new Exception("勾了一部分时全选框应为三态的 null");
                }

                if (!vm.ScriptFilesSummaryText.Contains("已选", StringComparison.Ordinal))
                {
                    throw new Exception("汇总文案里应显示已选数量");
                }

                // ---- 批量删脚本：勾上的删掉，没勾的留着 ----
                foreach (Models.ScriptEntry entry in vm.ScriptFiles)
                {
                    entry.IsChecked = entry.FileName is "批量删除 A.ps1" || entry.FileName is "批量删除 B.ps1";
                }

                (int deleted, List<string> skipped) = vm.DeleteScriptFiles(
                    vm.ScriptFiles.Where(static entry => entry.IsChecked).ToList());

                if (deleted != 2)
                {
                    throw new Exception($"应删掉 2 个脚本，实际 {deleted}");
                }

                if (skipped.Count != 0)
                {
                    throw new Exception("没被引用的脚本不该被跳过");
                }

                if (library.Exists(s1.FileName) || library.Exists(s2.FileName))
                {
                    throw new Exception("勾选的脚本没被删掉");
                }

                if (!library.Exists(s3.FileName))
                {
                    throw new Exception("没勾选的脚本被误删了");
                }

                // ---- 被引用的脚本仍要拦住 ----
                var userTask = new Models.ScheduledTask
                {
                    Id = "selTask",
                    Name = "引用者",
                    ScriptFileName = s3.FileName,
                };
                vm.ScheduledTasks.Add(userTask);

                (int deleted2, List<string> skipped2) = vm.DeleteScriptFiles([vm.ScriptFiles.First(e => e.FileName == s3.FileName)]);

                if (deleted2 != 0 || skipped2.Count != 1 || !library.Exists(s3.FileName))
                {
                    throw new Exception("被任务引用的脚本必须跳过删除并给出原因");
                }

                // ---- 没勾选就点「删除所选」必须什么都不做 ----
                // 以前会退化成"删当前选中项"，一次误点就把正在看的那条删了（真踩过）。
                Models.ScriptEntry guard = library.Create("误删守卫", Models.TaskScriptType.PowerShell, "");
                vm.RefreshScriptListCommand.Execute(null);
                vm.SelectedScript = vm.ScriptFiles.First(entry => entry.FileName == guard.FileName);

                foreach (Models.ScriptEntry entry in vm.ScriptFiles)
                {
                    entry.IsChecked = false;
                }

                vm.DeleteCheckedScriptsCommand.ExecuteAsync(null).GetAwaiter().GetResult();

                if (!library.Exists(guard.FileName))
                {
                    throw new Exception("没勾选就点「删除所选」，却把当前选中的脚本删掉了");
                }

                int tasksBeforeIdleDelete = vm.ScheduledTasks.Count;
                vm.SelectedTask = vm.ScheduledTasks.FirstOrDefault();
                vm.DeleteCheckedTasksCommand.ExecuteAsync(null).GetAwaiter().GetResult();

                if (vm.ScheduledTasks.Count != tasksBeforeIdleDelete)
                {
                    throw new Exception("没勾选就点「删除所选」，却把当前选中的任务删掉了");
                }

                library.Delete(guard.FileName);
                vm.RefreshScriptListCommand.Execute(null);

                // ---- 批量删任务 ----
                vm.ScheduledTasks.Add(new Models.ScheduledTask { Id = "selTask2", Name = "任务二" });
                vm.ScheduledTasks.Add(new Models.ScheduledTask { Id = "selTask3", Name = "任务三" });

                if (vm.AllTasksChecked != false)
                {
                    throw new Exception("任务一个都没勾时全选框应为 false");
                }

                vm.AllTasksChecked = true;

                if (vm.AllTasksChecked != true)
                {
                    throw new Exception("任务全选失败");
                }

                // 配置里可能已经有用户的真实任务，所以只删本项自检自己造的那几个，
                // 断言也用相对数量 —— 不能隐含"配置必须是空的"这种前提。
                int realTaskCount = vm.ScheduledTasks.Count(
                    static task => !task.Id.StartsWith("selTask", StringComparison.Ordinal));

                List<Models.ScheduledTask> toRemove = vm.ScheduledTasks
                    .Where(static task => task.Id.StartsWith("selTask", StringComparison.Ordinal))
                    .ToList();

                int removed = vm.RemoveTasks(toRemove);

                if (removed != 3 || vm.ScheduledTasks.Count != realTaskCount)
                {
                    throw new Exception(
                        $"应删掉 3 个自检任务、剩 {realTaskCount} 个真实任务，实际删 {removed} 剩 {vm.ScheduledTasks.Count}");
                }

                if (!library.Exists(s3.FileName))
                {
                    throw new Exception("删任务不该连带删脚本");
                }
            }
            finally
            {
                foreach (Models.ScriptEntry entry in library.Scan())
                {
                    if (!preexisting.Contains(entry.FileName))
                    {
                        library.Delete(entry.FileName);
                    }
                }

                // 上面"全选"把用户的真实任务也勾上了，这里复原。
                // IsChecked 是 [JsonIgnore] 写不进配置，但让内存里的实例保持干净总归是对的。
                foreach (Models.ScheduledTask task in vm.ScheduledTasks)
                {
                    task.IsChecked = false;
                }

                vm.Dispose();
            }

            Console.WriteLine("[Verification] 30. 勾选管理（三态全选 / 批量删脚本 / 引用拦截 / 没勾选不误删 / 批量删任务不碰脚本）通过。");
        }
    }

    private static void Verify31ScriptLibraryScrollAndFont()
    {
        // 31. 界面可读性：脚本库页必须可滚动（以前底部被裁），全局字号已放大
        {
            var readableWindow = new Views.MainWindow();

            try
            {
                var scriptList = readableWindow.FindControl<ListBox>("ScriptListBox");

                if (scriptList is null)
                {
                    throw new Exception("找不到脚本列表 ScriptListBox");
                }

                bool scrollable = Avalonia.LogicalTree.LogicalExtensions
                    .GetLogicalAncestors(scriptList)
                    .OfType<ScrollViewer>()
                    .Any();

                if (!scrollable)
                {
                    throw new Exception("脚本库页没有外层 ScrollViewer，窗口一矮下面的编辑区就会被裁掉");
                }

                if (readableWindow.FontSize < 13)
                {
                    throw new Exception($"窗口默认字号 {readableWindow.FontSize}，应已放大到 13");
                }
            }
            finally
            {
                // 不 Close：OnClosing 会 SaveConfigAsync
            }

            Console.WriteLine("[Verification] 31. 界面可读性（脚本库页可滚动 / 窗口默认字号 13）通过。");
        }
    }

}
