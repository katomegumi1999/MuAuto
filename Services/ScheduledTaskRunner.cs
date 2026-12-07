using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MuAuto.Models;

namespace MuAuto.Services;

/// <summary>一次脚本执行的结果。</summary>
/// <param name="Stopped">被用户点了「停止执行」而中断（区别于超时）。</param>
public readonly record struct ScheduledTaskRunResult(
    int ExitCode,
    string Output,
    TimeSpan Elapsed,
    bool TimedOut,
    string StartupError,
    bool Stopped = false);

/// <summary>
/// 真正把脚本跑起来。
///
/// 这里**不再负责写脚本文件**：脚本库里的文件就是唯一来源，界面改完立刻落盘。
/// 执行只是"给一个已存在的文件路径，把它跑起来"，这样界面上看到的和实际跑的必然是同一份。
///
/// 编码细节（踩过就知道）：
/// - PowerShell 5.1 只认 **带 BOM 的 UTF-8**，不带 BOM 的中文脚本会被按 ANSI 解释成乱码
///   （写文件的事现在归 <see cref="ScriptLibrary"/>）；
/// - 输出解码不能写死任何单一编码：批处理按 GBK 或 UTF-8 落盘、PowerShell/VBS 输出又是别的编码，
///   所以按字节抓下来，最后交给 <see cref="ScriptOutputDecoder"/>（严格 UTF-8 → GBK 兜底）；
/// - 批处理的代码页要跟文件编码配对，见 <see cref="BuildBatchStartInfo"/>。
///
/// 三个"卡住"的坑（也都踩过）：
/// 1. <c>pause</c> / <c>Read-Host</c> 会等键盘输入。没人敲的时候它就永远停在那儿，
///    任务一直显示"执行中"。所以 stdin 必须重定向，并且**启动后立刻关掉**：
///    脚本读到的是 EOF，<c>pause</c> 直接往下走。
/// 2. <c>Kill(entireProcessTree)</c> 杀不掉 <c>conhost.exe</c>。子进程死了，但挂起的
///    控制台宿主仍然攥着重定向的 stdout 句柄，管道永远不 EOF —— 此时若
///    <c>await ReadToEndAsync()</c>，整个执行方法就永远停在那儿，连 finally 都进不去，
///    于是任务从"执行中"再也回不来。所以输出读取必须有上限时间，拿多少算多少。
/// 3. <c>WaitForExitAsync</c> 只在超时那一刻抛一次异常，超时后如果再等输出就掉进第 2 条的坑。
///    这里改成自己轮询，退出 / 超时 / 用户点停止三条出路都明确。
/// </summary>
public static class ScheduledTaskRunner
{
    /// <summary>最多保留多少字节的脚本输出。跑飞的脚本能吐几十 MB，界面只需要最后几行。</summary>
    private const int MaxCapturedBytes = 256 * 1024;

    /// <summary>进程结束后最多再等多久把管道里剩下的读完。见类注释第 2 条。</summary>
    private static readonly TimeSpan OutputDrainGrace = TimeSpan.FromMilliseconds(1200);

    /// <summary>轮询进程是否退出的间隔。</summary>
    private const int ExitPollMilliseconds = 120;

    /// <summary>
    /// 自动注入的兼容垫片目录（解决无控制台环境下 timeout.exe 报「不支持输入重新定向」的问题）。
    /// </summary>
    private static readonly Lazy<string> ShimsDirectory = new(InitShimsDirectory);

    private static string InitShimsDirectory()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MuAuto", "shims");
        try
        {
            Directory.CreateDirectory(dir);
            string timeoutCmdPath = Path.Combine(dir, "timeout.cmd");
            const string content =
                "@echo off\r\n" +
                "setlocal\r\n" +
                "set \"sec=1\"\r\n" +
                ":parse\r\n" +
                "if \"%~1\"==\"\" goto run\r\n" +
                "if /i \"%~1\"==\"/t\" (\r\n" +
                "    set \"sec=%~2\"\r\n" +
                "    shift\r\n" +
                "    shift\r\n" +
                "    goto parse\r\n" +
                ")\r\n" +
                "if /i \"%~1\"==\"/nobreak\" (\r\n" +
                "    shift\r\n" +
                "    goto parse\r\n" +
                ")\r\n" +
                "set \"arg=%~1\"\r\n" +
                "if not defined arg goto run\r\n" +
                "set \"first=%arg:~0,1%\"\r\n" +
                "if \"%first%\" geq \"0\" if \"%first%\" leq \"9\" set \"sec=%arg%\"\r\n" +
                "shift\r\n" +
                "goto parse\r\n" +
                ":run\r\n" +
                "if not defined sec set \"sec=1\"\r\n" +
                "set /a pcount=sec+1\r\n" +
                "ping -n %pcount% 127.0.0.1 >nul 2>&1\r\n" +
                "exit /b 0\r\n";

            if (!File.Exists(timeoutCmdPath) || File.ReadAllText(timeoutCmdPath) != content)
            {
                File.WriteAllText(timeoutCmdPath, content, Encoding.ASCII);
            }
        }
        catch
        {
            // 兜底：创建失败时不阻止任务执行
        }

        return dir;
    }

    /// <summary>
    /// 拼 <c>cmd.exe</c> 的启动参数：按脚本实际编码决定要不要先钉住代码页。
    /// </summary>
    private static ProcessStartInfo BuildBatchStartInfo(string scriptPath)
    {
        string arguments = ScriptLibrary.IsUtf8File(scriptPath)
            ? "/c \"" + scriptPath + "\""
            : "/c chcp 936>nul & \"" + scriptPath + "\"";

        var psi = new ProcessStartInfo("cmd.exe")
        {
            Arguments = arguments,
        };

        try
        {
            string shims = ShimsDirectory.Value;
            if (Directory.Exists(shims))
            {
                string currentPath = Environment.GetEnvironmentVariable("PATH") ?? "";
                psi.EnvironmentVariables["PATH"] = shims + ";" + currentPath;
            }
        }
        catch
        {
            // 忽略环境变量注入异常
        }

        return psi;
    }

    /// <summary>脚本原样执行，不做任何改写。</summary>
    public static async Task<ScheduledTaskRunResult> RunAsync(
        string scriptPath,
        TaskScriptType scriptType,
        int timeoutSeconds,
        CancellationToken token)
    {
        if (!File.Exists(scriptPath))
        {
            return new ScheduledTaskRunResult(
                -1, "", TimeSpan.Zero, false, "脚本文件不存在：" + Path.GetFileName(scriptPath));
        }

        if (scriptType == TaskScriptType.Batch && scriptPath.Contains('%', StringComparison.Ordinal))
        {
            // cmd 会把 %NAME% 展开成环境变量（哪怕它其实是文件路径的一部分），
            // 结果是"找不到文件"或者更糟——跑到了另一个路径上。与其静默失败，不如直接说清楚。
            return new ScheduledTaskRunResult(
                -1, "", TimeSpan.Zero, false,
                "批处理脚本的路径里含有 % ，cmd 会把它当环境变量展开，请把文件改名（去掉 %）后重试："
                + Path.GetFileName(scriptPath));
        }

        ProcessStartInfo startInfo = scriptType switch
        {
            // 用 -Command 包一层是为了先把输出编码切成 UTF-8，再执行脚本
            TaskScriptType.PowerShell => new ProcessStartInfo("powershell.exe")
            {
                Arguments = "-NoProfile -ExecutionPolicy Bypass -Command \"[Console]::OutputEncoding=[System.Text.Encoding]::UTF8; & '"
                            + scriptPath.Replace("'", "''") + "'\"",
            },

            TaskScriptType.Vbs => new ProcessStartInfo("cscript.exe")
            {
                Arguments = "//nologo \"" + scriptPath + "\"",
            },

            // .bat 不能直接 CreateProcess，必须过 cmd.exe。
            //
            // 代码页要和文件编码配对，否则 cmd 按字节读、按当前代码页换算字符位置，
            // 一旦不配对，行首偏移就会错，累积几行后把行首字母削掉 —— 报
            // `'cho' is not recognized`，半截中文被当成命令名。
            //
            // 所以这里**不强制任何一种编码，而是跟着文件实际编码走**：
            //   · 文件是 GBK（没写 chcp）→ 外面先 `chcp 936>nul` 把代码页钉死，
            //     不依赖目标机 cmd 的默认值（可能是 437 / 65001）；
            //   · 文件是 UTF-8（写了 chcp 65001）→ 不注入任何 chcp，让脚本自己那行说了算，
            //     否则就是"GBK 字节 + 65001 代码页"或"UTF-8 字节 + 936 代码页"，中文必炸。
            TaskScriptType.Batch => BuildBatchStartInfo(scriptPath),

            _ => throw new NotSupportedException("未知的脚本类型：" + scriptType),
        };

        startInfo.UseShellExecute = false;
        startInfo.CreateNoWindow = true;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;

        // 重定向 stdin 的目的不是给脚本喂输入，而是**让 pause / Read-Host 拿到 EOF**。
        // 不重定向的话它们继承父进程的控制台输入，永远等不到键盘，任务就卡死在"执行中"。
        startInfo.RedirectStandardInput = true;

        startInfo.StandardOutputEncoding = Encoding.UTF8;
        startInfo.StandardErrorEncoding = Encoding.UTF8;
        startInfo.StandardInputEncoding = Encoding.UTF8;        using Process process = new() { StartInfo = startInfo };
        Stopwatch stopwatch = Stopwatch.StartNew();

        try
        {
            process.Start();
        }
        catch (Exception ex)
        {
            return new ScheduledTaskRunResult(-1, "", stopwatch.Elapsed, false, "启动进程失败：" + ex.Message);
        }

        // 立刻关掉：脚本一读 stdin 就是 EOF，pause 直接过。
        try
        {
            process.StandardInput.Close();
        }
        catch
        {
            // 关不掉不影响主流程，最坏情况退化成"靠超时兜底"
        }

        // 自己抽水，而不是 ReadToEndAsync：进程被杀之后管道可能永远不给 EOF，
        // ReadToEndAsync 会一直挂着；自己抽还能在超时后把已经读到的部分交出去。
        //
        // 抽的是**字节**而非字符：命令行输出没有可靠的编码声明（我们自己建的 .bat 是 UTF-8，
        // 用户从别处导入的可能是 GBK），统一留到最后一并解码，见 ScriptOutputDecoder。
        using MemoryStream stdoutBuffer = new();
        using MemoryStream stderrBuffer = new();
        using CancellationTokenSource pumpCts = new();

        Task pumpOut = PumpAsync(process.StandardOutput.BaseStream, stdoutBuffer, pumpCts.Token);
        Task pumpErr = PumpAsync(process.StandardError.BaseStream, stderrBuffer, pumpCts.Token);

        int timeoutMs = Math.Max(ScheduledTask.TimeoutSecondsMin, timeoutSeconds) * 1000;
        bool timedOut = false;
        bool stopped = false;

        while (true)
        {
            if (HasExited(process)) break;

            if (token.IsCancellationRequested)
            {
                stopped = true;
                break;
            }

            if (stopwatch.ElapsedMilliseconds >= timeoutMs)
            {
                timedOut = true;
                break;
            }

            try
            {
                await Task.Delay(ExitPollMilliseconds, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                stopped = true;
                break;
            }
        }

        if (timedOut || stopped)
        {
            KillTree(process);
        }

        // 给抽水器一点时间把缓冲区里的剩货读完；拿不到就放弃，绝不无限等（见类注释第 2 条）。
        try
        {
            await Task.WhenAny(Task.WhenAll(pumpOut, pumpErr), Task.Delay(OutputDrainGrace))
                .ConfigureAwait(false);
        }
        catch
        {
            // WhenAll 里某个任务抛了也不影响我们要的数据
        }

        try
        {
            pumpCts.Cancel();
        }
        catch
        {
            // ignore
        }

        string output = ComposeOutput(stdoutBuffer, stderrBuffer);

        stopwatch.Stop();

        int exitCode = -1;
        if (!timedOut && !stopped)
        {
            try
            {
                if (process.HasExited) exitCode = process.ExitCode;
            }
            catch
            {
                exitCode = -1;
            }
        }

        return new ScheduledTaskRunResult(exitCode, output, stopwatch.Elapsed, timedOut, "", stopped);
    }

    private static bool HasExited(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch
        {
            // 句柄没了就当作已退出，别让轮询自己抛异常卡死
            return true;
        }
    }

    private static void KillTree(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch
        {
            // 进程可能已经自己退了，杀不动就算了
        }
    }

    /// <summary>
    /// 把一个输出流抽到 <paramref name="sink"/> 里，直到 EOF / 取消 / 到达上限。
    /// 任何异常都吞掉：进程被杀、管道被关都属于正常收尾，已经读到的部分照样有用。
    /// </summary>
    private static async Task PumpAsync(Stream stream, MemoryStream sink, CancellationToken token)
    {
        byte[] buffer = new byte[1024];

        try
        {
            while (!token.IsCancellationRequested)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
                if (read <= 0) break;

                lock (sink)
                {
                    if (sink.Length < MaxCapturedBytes)
                    {
                        sink.Write(buffer, 0, read);
                    }
                }
            }
        }
        catch
        {
            // 见方法注释
        }
    }

    private static string ComposeOutput(MemoryStream stdoutBuffer, MemoryStream stderrBuffer)
    {
        string stdout = DecodeSink(stdoutBuffer);
        string stderr = DecodeSink(stderrBuffer);

        return string.Join(
            Environment.NewLine,
            new[] { stdout, stderr }.Where(static text => !string.IsNullOrWhiteSpace(text)));
    }

    private static string DecodeSink(MemoryStream sink)
    {
        byte[] bytes;

        // lock 的对象和抽水里用的是同一个实例（MemoryStream 本身）
        lock (sink)
        {
            bytes = sink.ToArray();
        }

        return ScriptOutputDecoder.Decode(bytes);
    }
}
