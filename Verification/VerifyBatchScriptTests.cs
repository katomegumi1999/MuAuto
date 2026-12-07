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
    private static void Verify37BatchScript()
    {
        // 37. 批处理（.bat）脚本类型
        //     .bat 的坑和 ps1 / vbs 完全不在一个位置：
        //     编码要求正好相反（必须无 BOM），执行还要过 cmd.exe 且得先 chcp，
        //     所以这里既验静态规则，也真跑一个脚本把中文输出读回来。
        {
            void AssertBatText(string what, string actual, string expected)
            {
                if (!string.Equals(actual, expected, StringComparison.Ordinal))
                {
                    throw new Exception($"{what}：实际 \"{actual}\"，期望 \"{expected}\"");
                }
            }

            // ---- 扩展名映射：新建用 .bat，原有的两种不能被改坏 ----
            AssertBatText("批处理扩展名", Services.ScriptLibrary.ExtensionOf(Models.TaskScriptType.Batch), ".bat");
            AssertBatText("PowerShell 扩展名", Services.ScriptLibrary.ExtensionOf(Models.TaskScriptType.PowerShell), ".ps1");
            AssertBatText("VBScript 扩展名", Services.ScriptLibrary.ExtensionOf(Models.TaskScriptType.Vbs), ".vbs");

            // ---- 识别：大小写不敏感，.cmd 也算批处理（从别处拷来的多半是 .cmd） ----
            if (Services.ScriptLibrary.TypeOf("x.bat") != Models.TaskScriptType.Batch
                || Services.ScriptLibrary.TypeOf("x.BAT") != Models.TaskScriptType.Batch
                || Services.ScriptLibrary.TypeOf("x.cmd") != Models.TaskScriptType.Batch
                || Services.ScriptLibrary.TypeOf("x.CMD") != Models.TaskScriptType.Batch)
            {
                throw new Exception(".bat / .cmd（含大写）都应识别为批处理");
            }

            if (Services.ScriptLibrary.TypeOf("x.ps1") != Models.TaskScriptType.PowerShell
                || Services.ScriptLibrary.TypeOf("x.vbs") != Models.TaskScriptType.Vbs)
            {
                throw new Exception("原有 .ps1 / .vbs 的类型识别被改坏了");
            }

            if (!Services.ScriptLibrary.IsScriptFile("x.bat") || !Services.ScriptLibrary.IsScriptFile("x.cmd"))
            {
                throw new Exception(".bat / .cmd 应被当成脚本文件收进脚本库");
            }

            // ---- 编码：这是 .bat 最容易埋雷的地方，BOM 必须为空 ----
            //     cmd.exe 不跳过 BOM，带 BOM 的 .bat 第一行会变成 "﻿@echo off"，
            //     报 "'' 不是内部或外部命令"，而且报完还继续跑，特别容易漏看。
            byte[] batPreamble = Services.ScriptLibrary.EncodingFor("x.bat").GetPreamble();
            if (batPreamble.Length != 0)
            {
                throw new Exception($".bat 必须无 BOM 落盘，实际 BOM 长度 {batPreamble.Length}");
            }

            if (Services.ScriptLibrary.EncodingFor("x.cmd").GetPreamble().Length != 0)
            {
                throw new Exception(".cmd 也必须无 BOM 落盘");
            }

            // 回归：改了 EncodingFor 之后，原来两种的 BOM 不能跟着丢
            if (Services.ScriptLibrary.EncodingFor("x.ps1").GetPreamble().Length != 3)
            {
                throw new Exception(".ps1 必须保持 UTF-8 with BOM（PS 5.1 只认这个）");
            }

            if (Services.ScriptLibrary.EncodingFor("x.vbs").GetPreamble().Length != 2)
            {
                throw new Exception(".vbs 必须保持 UTF-16 LE with BOM（WSH 只认这个）");
            }

            // ---- 落盘 / 类型切换 / 真执行 ----
            string batDir = Path.Combine(Path.GetTempPath(), "muauto_bat_" + Guid.NewGuid().ToString("N")[..8]);

            try
            {
                var batLibrary = new Services.ScriptLibrary(batDir);

                // 必须用 CRLF：cmd 对只有 LF 的批处理文件在 label / exit /b / goto 上有已知解析问题。
                //
                // 这里**故意写多行中文且不写 chcp**。踩过的坑：cmd 解析 bat 时按当前代码页
                // 把字节换算成字符位置，UTF-8 的中文占 3 字节，换算会错位，累积到某一行就把
                // 行首字母削掉 —— 用户报的就是 `'??出信息成功' is not recognized`
                // （`echo 输` 被吃掉，剩下的半截被当成命令名）。
                // 实测 12 行长中文：UTF-8（不管外层/内层 chcp）必错位，GBK + 全程 936 全对。
                // 所以 .bat 现在按系统 ANSI 落盘。只写一行中文的测试根本压不出这个问题。
                const string batSource =
                    "@echo off" + "\r\n"
                    + "echo ================================" + "\r\n"
                    + "echo 中文输出测试" + "\r\n"
                    + "echo 第一步：初始化参数" + "\r\n"
                    + "echo 第二步：执行核心逻辑（含全角括号）" + "\r\n"
                    + "echo 第三步：这是一行足够长的中文，用来暴露行首错位问题" + "\r\n"
                    + "echo 输出信息成功" + "\r\n"
                    + "exit /b 7";

                Models.ScriptEntry batEntry = batLibrary.Create("批处理编码", Models.TaskScriptType.Batch, batSource);

                if (!batEntry.FileName.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
                {
                    throw new Exception($"批处理脚本扩展名错误：{batEntry.FileName}");
                }

                if (batEntry.ScriptType != Models.TaskScriptType.Batch)
                {
                    throw new Exception($"ScriptEntry 的类型不对：{batEntry.ScriptType}");
                }

                // 落盘字节不能有 BOM（上面对 Encoding 的断言是理论值，这里看实际文件）
                byte[] batBytes = File.ReadAllBytes(batLibrary.GetPath(batEntry.FileName));
                if (batBytes.Length >= 3 && batBytes[0] == 0xEF && batBytes[1] == 0xBB && batBytes[2] == 0xBF)
                {
                    throw new Exception("批处理文件实际落盘时带了 UTF-8 BOM，cmd 会解析失败");
                }

                if (batBytes.Length == 0)
                {
                    throw new Exception("批处理文件落盘后是空的");
                }

                if (batBytes[0] != '@')
                {
                    throw new Exception($"批处理文件的首字节应是 '@'，实际 0x{batBytes[0]:X2}");
                }

                // 落盘必须是系统 ANSI（GBK）：中文「中」在 GBK 里是 D6 D0。
                // 如果是 UTF-8，这里会是 E4 B8 AD —— 那 cmd 解析多行中文时必然错位。
                if (batBytes.AsSpan().IndexOf(new byte[] { 0xD6, 0xD0 }) < 0)
                {
                    throw new Exception(
                        "批处理文件没有按系统 ANSI(GBK) 落盘（找不到「中」的 GBK 字节 D6 D0）。"
                        + "UTF-8 的 .bat 会被 cmd 解析错位，多行中文必然报 not recognized");
                }

                if (batBytes.AsSpan().IndexOf(new byte[] { 0xE4, 0xB8, 0xAD }) >= 0)
                {
                    throw new Exception("批处理文件里出现了 UTF-8 编码的中文，说明又按 UTF-8 落盘了");
                }

                // 读回来要一模一样。注意 ReadContent 对批处理统一折成 LF（界面用），
                // 磁盘上才是 CRLF —— 所以期望值也要折一下。
                AssertBatText(
                    "批处理读回内容",
                    batLibrary.ReadContent(batEntry.FileName),
                    batSource.Replace("\r\n", "\n"));

                // ---- 真跑一次 ----
                //     这条是整个验证里最硬的：.bat 是 GBK，cmd 按本机 ANSI 输出，
                //     我们必须能按 ANSI 兜底解码出正确中文；同时多行中文不能被 cmd 削掉行首。
                //     用 Task.Run 包一层，避免万一存在同步上下文时 .GetResult() 死锁。
                var batRun = Task.Run(() => Services.ScheduledTaskRunner.RunAsync(
                        batLibrary.GetPath(batEntry.FileName),
                        Models.TaskScriptType.Batch,
                        20,
                        CancellationToken.None))
                    .GetAwaiter().GetResult();

                if (batRun.StartupError.Length > 0)
                {
                    throw new Exception($"批处理启动失败：{batRun.StartupError}");
                }

                if (batRun.TimedOut)
                {
                    throw new Exception("批处理执行超时（一个 echo 不该超时）");
                }

                if (batRun.ExitCode != 7)
                {
                    throw new Exception($"批处理退出码应透传为 7，实际 {batRun.ExitCode}");
                }

                if (!batRun.Output.Contains("中文输出测试", StringComparison.Ordinal))
                {
                    throw new Exception(
                        "批处理的中文输出没能正确解码（GBK 输出没有走 ANSI 兜底）。"
                        + $"实际输出：\"{batRun.Output.Trim()}\"");
                }

                // 多行中文：每一行都得健在。cmd 一旦按 UTF-8 的 3 字节换算行位置，
                // 就会从某一行开始把行首字母削掉 —— 这几条就是那个 bug 的哨兵。
                foreach (string expected in new[]
                         {
                             "第一步：初始化参数",
                             "第二步：执行核心逻辑（含全角括号）",
                             "第三步：这是一行足够长的中文，用来暴露行首错位问题",
                             "输出信息成功",
                         })
                {
                    if (!batRun.Output.Contains(expected, StringComparison.Ordinal))
                    {
                        throw new Exception(
                            $"批处理里的中文行「{expected}」没有完整输出，很可能被 cmd 削掉了行首。"
                            + $"实际输出：\"{batRun.Output.Trim()}\"");
                    }
                }

                if (batRun.Output.Contains("is not recognized", StringComparison.OrdinalIgnoreCase))
                {
                    throw new Exception(
                        "批处理把某行中文当成命令去执行了（cmd 解析 bat 时行首错位）—— "
                        + "检查 .bat 是不是 UTF-8、是不是 LF 换行、或执行时套了 chcp 65001。"
                        + $"实际输出：\"{batRun.Output.Trim()}\"");
                }

                // ---- 粘贴进来的 LF 内容：落盘必须转成 CRLF ----
                //     这是真凶那一刀。用户从网页/文档粘贴脚本，换行是 LF，原样落盘后
                //     cmd 把行切错，行首 echo 被啃掉一两个字母 → `'cho' is not recognized`
                //     + 一堆乱码。看着像编码问题，其实编码一个字节都没错。
                const string lfSource = "@echo off\necho 粘贴来的中文行\necho 第二行中文\nexit /b 3";
                Models.ScriptEntry lfEntry = batLibrary.Create("粘贴版", Models.TaskScriptType.Batch, lfSource);

                string lfOnDisk = Services.ScriptLibrary.DecodeBytes(
                    File.ReadAllBytes(batLibrary.GetPath(lfEntry.FileName)));

                if (Services.ScriptLibrary.HasBareLf(lfOnDisk))
                {
                    throw new Exception(
                        "LF 换行的脚本被原样落盘了 —— cmd 只认 CRLF，会把行切错并报 "
                        + "'cho' is not recognized。落盘前必须统一成 CRLF");
                }

                if (!lfOnDisk.Contains("\r\n", StringComparison.Ordinal))
                {
                    throw new Exception("批处理落盘后没有 CRLF 换行");
                }

                // 读回界面时反过来用 LF：TextBox 里塞 \r 会出现多余字符
                if (batLibrary.ReadContent(lfEntry.FileName).Contains('\r'))
                {
                    throw new Exception("ReadContent 把 CRLF 原样交给界面了，TextBox 里会多出 \\r");
                }

                var lfRun = Task.Run(() => Services.ScheduledTaskRunner.RunAsync(
                        batLibrary.GetPath(lfEntry.FileName),
                        Models.TaskScriptType.Batch,
                        20,
                        CancellationToken.None))
                    .GetAwaiter().GetResult();

                if (lfRun.ExitCode != 3)
                {
                    throw new Exception($"LF 来源的脚本退出码应是 3，实际 {lfRun.ExitCode}");
                }

                if (!lfRun.Output.Contains("粘贴来的中文行", StringComparison.Ordinal)
                    || !lfRun.Output.Contains("第二行中文", StringComparison.Ordinal))
                {
                    throw new Exception(
                        "LF 来源的脚本执行后中文行不对（很可能没转 CRLF）。"
                        + $"实际输出：\"{lfRun.Output.Trim()}\"");
                }

                if (lfRun.Output.Contains("is not recognized", StringComparison.OrdinalIgnoreCase))
                {
                    throw new Exception(
                        "LF 来源的脚本被 cmd 切错了行（没转 CRLF）。"
                        + $"实际输出：\"{lfRun.Output.Trim()}\"");
                }

                // ---- 输出解码：UTF-8 与 GBK 都得认 ----
                //     MuAuto 自己建的脚本是 UTF-8，用户从别处导入的可能是 GBK。
                //     这里直接喂字节给解码器，不依赖任何文件。
                if (Services.ScriptOutputDecoder.Decode(System.Text.Encoding.UTF8.GetBytes("中文输出")) != "中文输出")
                {
                    throw new Exception("ScriptOutputDecoder 没能正确解码 UTF-8 中文");
                }

                // GBK 的「中文」= D6 D0 CE C4，按 UTF-8 解是非法序列，必须走 ANSI 兜底
                if (Services.ScriptOutputDecoder.Decode([0xD6, 0xD0, 0xCE, 0xC4]) != "中文")
                {
                    throw new Exception("ScriptOutputDecoder 没能按 GBK 兜底解码中文");
                }

                // ---- 936 必须真的可用 ----
                //     整个批处理方案压在这一条上：文件按 GBK 写、执行时 chcp 936、输出按 936 解。
                //     如果这台机器压根没有 936（英文系统没装中文支持），GbkEncoding 会退化成
                //     CP_ACP，中文会被写成 '?'，必须在这里说清楚，而不是等用户看到一堆问号。
                if (Services.GbkEncoding.ActiveCodePage != Services.GbkEncoding.GbkCodePage)
                {
                    throw new Exception(
                        $"这台机器拿不到 936(GBK) 代码页（实际退化到 {Services.GbkEncoding.ActiveCodePage}），"
                        + "批处理脚本里的中文会被写成问号。请到「设置 → 时间和语言 → 语言」安装中文语言包");
                }

                // ---- 批处理模板里不能有 chcp ----
                //     .bat 是 GBK、执行时外层已经 chcp 936；脚本里再写 chcp（尤其 65001）
                //     会把 cmd 带回 3 字节换算法，多行中文立刻错位。
                string batchTemplate = ViewModels.MainViewModel.DefaultScript(Models.TaskScriptType.Batch);

                if (batchTemplate.Contains("chcp", StringComparison.OrdinalIgnoreCase))
                {
                    throw new Exception(
                        "批处理模板里又出现了 chcp —— .bat 是 GBK + 936 全程，不需要也不允许切代码页，"
                        + "切了 cmd 解析多行中文就会削掉行首。模板现在长这样：\n" + batchTemplate);
                }

                // ---- 类型切换：.ps1 → .bat 必须重写编码，不能只改扩展名 ----
                Models.ScriptEntry psEntry = batLibrary.Create("换类型", Models.TaskScriptType.PowerShell, "Write-Output 1");
                string switched = batLibrary.Rename(psEntry.FileName, "换类型", Models.TaskScriptType.Batch);

                if (!switched.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
                {
                    throw new Exception($"改类型后扩展名应是 .bat，实际 {switched}");
                }

                byte[] switchedBytes = File.ReadAllBytes(batLibrary.GetPath(switched));
                if (switchedBytes.Length >= 3 && switchedBytes[0] == 0xEF && switchedBytes[1] == 0xBB && switchedBytes[2] == 0xBF)
                {
                    throw new Exception(".ps1 改成 .bat 时没按新编码重写，BOM 留下来了 —— cmd 会解析失败");
                }

                AssertBatText("改类型后内容不丢", batLibrary.ReadContent(switched), "Write-Output 1");

                // 再切回 .ps1，BOM 要回得来
                string back = batLibrary.Rename(switched, "换类型", Models.TaskScriptType.PowerShell);
                byte[] backBytes = File.ReadAllBytes(batLibrary.GetPath(back));
                if (backBytes.Length < 3 || backBytes[0] != 0xEF || backBytes[1] != 0xBB || backBytes[2] != 0xBF)
                {
                    throw new Exception(".bat 切回 .ps1 时 BOM 没补回来");
                }

                // ---- 旧文件归一：直接用用户报的那个脚本当回归样本 ----
                //     他贴的是（注意第一行被文档转义污染了）：
                //         @//echo/ off
                //         chcp 65001 >nul
                //         C:\software\wakemeonlan-x64\WakeMeOnLan.exe /wakeup MUMU
                //         echo ✅ 已成功发送唤醒信号
                //         exit
                //     两个真问题：① 首行不是命令，cmd 报 "'//echo/' 不是内部或外部命令"，
                //     且 @echo off 没生效导致整屏回显；② 文件是 UTF-8 带 chcp 65001，
                //     而旧逻辑按 GBK 覆盖保存 → "GBK 字节 + 65001 代码页"，中文整片变 ▯。
                const string userBat =
                    "@//echo/ off\n"
                    + "chcp 65001 >nul\n"
                    + "echo [模拟] WakeMeOnLan /wakeup MUMU\n"
                    + "echo ✅ 已成功发送唤醒信号\n"
                    + "exit /b 0";

                string userPath = batLibrary.GetPath("唤醒.bat");
                File.WriteAllText(
                    userPath, userBat,
                    new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

                if (!batLibrary.NormalizeBatchScripts().Contains("唤醒.bat"))
                {
                    throw new Exception("首行损坏 / LF 换行的 .bat 没被识别出来修");
                }

                byte[] userBytes = File.ReadAllBytes(userPath);
                string userOnDisk = Services.ScriptLibrary.DecodeBytes(userBytes);
                string userNow = batLibrary.ReadContent("唤醒.bat");

                if (userNow.Contains("//echo", StringComparison.Ordinal))
                {
                    throw new Exception(
                        "首行 '@//echo/ off' 没被修成 '@echo off' —— 它会报 '//echo/' 不是内部或外部命令，"
                        + "而且 @echo off 不生效导致整屏回显。实际内容：\n" + userNow);
                }

                // 关键回归点：脚本声明了 chcp 65001，就必须**保持 UTF-8**。
                // 旧逻辑按 GBK 覆盖保存，结果是 GBK 字节配 65001 代码页 → 中文全变 ▯。
                if (userBytes.AsSpan().IndexOf(new byte[] { 0xD2, 0xD1 }) >= 0)
                {
                    throw new Exception(
                        "脚本声明了 chcp 65001，归一却把它转成了 GBK —— "
                        + "GBK 字节配 65001 代码页，中文会整片变 ▯");
                }

                // emoji 是 UTF-8 独有的（GBK 存不下），它还在就证明文件仍是 UTF-8
                if (userBytes.AsSpan().IndexOf(new byte[] { 0xE2, 0x9C, 0x85 }) < 0)
                {
                    throw new Exception("UTF-8 的 emoji 丢了 —— 文件不是按 UTF-8 原样保留的");
                }

                if (Services.ScriptLibrary.HasBareLf(userOnDisk))
                {
                    throw new Exception("归一之后还是 LF 换行，cmd 会把行切错");
                }

                if (!userNow.Contains("chcp 65001", StringComparison.OrdinalIgnoreCase))
                {
                    throw new Exception("归一不该动脚本里的 chcp 声明 —— 那是用户自己写的代码页");
                }

                if (!userNow.Contains("已成功发送唤醒信号", StringComparison.Ordinal))
                {
                    throw new Exception("归一过程把脚本内容弄丢了：\n" + userNow);
                }

                // 二次调用必须空转
                if (batLibrary.NormalizeBatchScripts().Count != 0)
                {
                    throw new Exception("归一不幂等 —— 已经正常的 .bat 被又改了一遍");
                }

                // 真跑一次：修完之后必须能跑，退出码 0，中文和 emoji 都在
                var userRun = Task.Run(() => Services.ScheduledTaskRunner.RunAsync(
                        userPath, Models.TaskScriptType.Batch, 20, CancellationToken.None))
                    .GetAwaiter().GetResult();

                if (userRun.ExitCode != 0)
                {
                    throw new Exception(
                        $"修好后的唤醒脚本退出码应为 0，实际 {userRun.ExitCode}。"
                        + $"输出：\"{userRun.Output.Trim()}\"");
                }

                if (!userRun.Output.Contains("已成功发送唤醒信号", StringComparison.Ordinal))
                {
                    throw new Exception(
                        "修好后的脚本没输出正确中文。实际输出：" + $"\"{userRun.Output.Trim()}\"");
                }

                if (userRun.Output.Contains("is not recognized", StringComparison.OrdinalIgnoreCase)
                    || userRun.Output.Contains("不是内部或外部命令", StringComparison.Ordinal))
                {
                    throw new Exception(
                        "修好后的脚本里还有'不是内部或外部命令'。实际输出：" + $"\"{userRun.Output.Trim()}\"");
                }

                // ---- 纯函数单测 ----
                AssertBatText("修坏掉的 @echo off", Services.ScriptLibrary.FixBrokenEchoOff("@//echo/ off\necho hi"), "@echo off\necho hi");
                AssertBatText("修 @ echo off", Services.ScriptLibrary.FixBrokenEchoOff("@ echo off\necho hi"), "@echo off\necho hi");
                AssertBatText("正常 @echo off 不碰", Services.ScriptLibrary.FixBrokenEchoOff("@echo off\necho hi"), "@echo off\necho hi");
                AssertBatText("echo hello 不当成开关", Services.ScriptLibrary.FixBrokenEchoOff("echo hello\necho hi"), "echo hello\necho hi");
                AssertBatText("长行不碰", Services.ScriptLibrary.FixBrokenEchoOff("@echo off 后面还有很多东西这里不该动\necho hi"), "@echo off 后面还有很多东西这里不该动\necho hi");

                // chcp 声明识别
                if (!Services.ScriptLibrary.DeclaresChcp("chcp 65001>nul", 65001)
                    || !Services.ScriptLibrary.DeclaresChcp("CHCP 65001 >nul", 65001)
                    || Services.ScriptLibrary.DeclaresChcp("rem chcp 65001", 65001)
                    || Services.ScriptLibrary.DeclaresChcp("chcp 650012", 65001)
                    || Services.ScriptLibrary.DeclaresChcp("chcp 936>nul", 65001))
                {
                    throw new Exception("chcp 声明识别有误（注释行、chcp 936、chcp 650012 都不该算 65001）");
                }

                // 编码跟随声明：写了 65001 → UTF-8 无 BOM；没写 → GBK
                var utf8Pick = Services.ScriptLibrary.EncodingFor("x.bat", "chcp 65001>nul\r\necho 中文");
                var gbkPick = Services.ScriptLibrary.EncodingFor("x.bat", "@echo off\r\necho 中文");

                if (utf8Pick.CodePage != 65001 || utf8Pick.GetPreamble().Length != 0)
                {
                    throw new Exception($"声明了 chcp 65001 却不是 UTF-8 无 BOM（实际 {utf8Pick.CodePage}）");
                }

                if (!ReferenceEquals(gbkPick, Services.GbkEncoding.Instance))
                {
                    throw new Exception($"没声明 chcp 时应该按 GBK 存，实际 {gbkPick.GetType().Name}");
                }

                // ---- 执行前体检：注定失败的命令要翻译成人话，且不许改脚本 ----
                File.WriteAllText(
                    batLibrary.GetPath("体检.bat"),
                    "@echo off\r\necho 唤醒\r\ntimeout /t 1 >nul\r\nexit",
                    Services.ScriptLibrary.EncodingFor("体检.bat"));

                // timeout 不再上报：ScheduledTaskRunner 会注入 timeout.cmd 垫片接管无控制台环境
                if (batLibrary.FindBatchPitfalls("体检.bat").Count != 0)
                {
                    throw new Exception("timeout 被误报成问题了 —— 运行时已注入 timeout.cmd 垫片");
                }

                // 体检只提示不改：文件内容必须一字不差
                string afterCheck = Services.ScriptLibrary.DecodeBytes(
                    File.ReadAllBytes(batLibrary.GetPath("体检.bat")));

                if (!afterCheck.Contains("timeout /t 1 >nul", StringComparison.Ordinal))
                {
                    throw new Exception("体检把用户脚本改了 —— 只能提示，不能替用户做决定");
                }

                // pause 不该上报：stdin 已关闭，它读到 EOF 就继续，不卡也不报错。
                // 为它每次弹警告只会淹没真正的问题。
                File.WriteAllText(
                    batLibrary.GetPath("正常.bat"),
                    "@echo off\r\necho 中文\r\npause\r\nexit /b 0",
                    Services.ScriptLibrary.EncodingFor("正常.bat"));

                if (batLibrary.FindBatchPitfalls("正常.bat").Count != 0)
                {
                    throw new Exception("pause 被误报成问题了 —— 它在这个环境里完全正常");
                }
            }
            finally
            {
                try
                {
                    if (Directory.Exists(batDir)) Directory.Delete(batDir, recursive: true);
                }
                catch
                {
                    // 临时目录删不掉不影响结论
                }
            }

            // ---- 显示名：新加的"批处理"不能在界面上露出英文 ----
            AssertBatText("下拉框完整名", Models.TaskScriptTypeNames.Full(Models.TaskScriptType.Batch), "批处理 (.bat)");
            AssertBatText("日志短名", Models.TaskScriptTypeNames.Short(Models.TaskScriptType.Batch), "批处理");

            AssertBatText("ps1 完整名没被改坏", Models.TaskScriptTypeNames.Full(Models.TaskScriptType.PowerShell), "PowerShell (.ps1)");
            AssertBatText("vbs 完整名没被改坏", Models.TaskScriptTypeNames.Full(Models.TaskScriptType.Vbs), "VBScript (.vbs)");

            object? converted = Controls.TaskEnumTextConverter.Instance.Convert(
                Models.TaskScriptType.Batch, typeof(string), null, System.Globalization.CultureInfo.InvariantCulture);

            AssertBatText("下拉框模板渲染", converted as string ?? "(null)", "批处理 (.bat)");

            // ---- VM：下拉框的可选类型里要有三项 ----
            ViewModels.MainViewModel? batVm = null;

            try
            {
                batVm = new ViewModels.MainViewModel();

                if (batVm.AvailableScriptTypes.Count != 3
                    || !batVm.AvailableScriptTypes.Contains(Models.TaskScriptType.Batch))
                {
                    throw new Exception(
                        $"脚本类型下拉应有 3 项且包含批处理，实际 {batVm.AvailableScriptTypes.Count} 项");
                }
            }
            finally
            {
                batVm?.Dispose();
            }

            Console.WriteLine("[Verification] 37. 批处理脚本类型（.bat/.cmd 识别 / 无 BOM / CRLF 换行 / 编码跟随脚本 chcp 声明 / 首行 @//echo/ off 自动修好 / 用户唤醒脚本真跑退出码 0 / 退出码透传 / 类型切换重写编码 / 归一幂等 / 执行前 timeout 体检且不改脚本 / 下拉框显示名）通过。");
        }
    }

}
