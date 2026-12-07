using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using MuAuto.Models;

namespace MuAuto.Services;

/// <summary>
/// 脚本库：一个目录 + 若干 <c>.ps1</c> / <c>.vbs</c> 文件。
///
/// <para>
/// 设计上"脚本就是文件"，不额外维护一份 JSON 清单 —— 这样用户随时能在资源管理器里
/// 增删改，再点一次刷新就能看到；也不存在"配置里的内容和磁盘上的文件谁为准"的问题。
/// 代价是脚本的显示名就等于文件名，改名要走 <see cref="Rename"/> 顺带改文件。
/// </para>
///
/// <para>
/// 编码规则（踩过就知道）：
/// PowerShell 5.1 只认**带 BOM 的 UTF-8**，不带 BOM 的中文会被按 ANSI 读成乱码；
/// VBScript 由 WSH 解析，必须是 **UTF-16 LE with BOM**；
/// 批处理两条硬约束：**不能带 BOM**（cmd 会把 EF BB BF 当成命令的一部分，首行报
/// "'' 不是内部或外部命令"），**也不能是 UTF-8**（cmd 按当前代码页把字节换算成字符位置，
/// UTF-8 的中文占 3 字节，多行之后行首会被削掉，详见 <see cref="GbkEncoding"/>）。
/// 所以 .bat 按 GBK(936) 落盘，执行时显式 chcp 936 把两头对齐。
/// </para>
/// </summary>
public sealed class ScriptLibrary
{
    public const string PowerShellExtension = ".ps1";
    public const string VbsExtension = ".vbs";

    /// <summary>新建批处理脚本时用这个扩展名。</summary>
    public const string BatchExtension = ".bat";

    /// <summary>识别时也接受 .cmd —— 从别处拷来的批处理多半是这个后缀，不该被当成未知文件忽略掉。</summary>
    public const string CmdExtension = ".cmd";

    private static readonly string[] KnownExtensions =
        [PowerShellExtension, VbsExtension, BatchExtension, CmdExtension];

    public ScriptLibrary(string directoryPath)
    {
        DirectoryPath = directoryPath;
    }

    public string DirectoryPath { get; }

    /// <summary>扫目录。目录不存在时返回空列表（而不是抛），第一次打开软件时就是这个状态。</summary>
    public List<ScriptEntry> Scan()
    {
        var result = new List<ScriptEntry>();

        if (!Directory.Exists(DirectoryPath))
        {
            return result;
        }

        foreach (string path in Directory.EnumerateFiles(DirectoryPath))
        {
            if (!IsScriptFile(path))
            {
                continue;
            }

            var info = new FileInfo(path);
            result.Add(new ScriptEntry(info.Name, TypeOf(info.Name), info.Length, info.LastWriteTime));
        }

        return result
            .OrderBy(static entry => ScriptBaseName(entry.FileName), StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public string GetPath(string fileName) => Path.Combine(DirectoryPath, fileName);

    public bool Exists(string? fileName)
        => !string.IsNullOrWhiteSpace(fileName) && File.Exists(GetPath(fileName));

    /// <summary>
    /// 新建一个脚本文件。名字会去掉非法字符，重名时自动加 <c>(2)</c> 之类的后缀。
    /// </summary>
    public ScriptEntry Create(string? baseName, TaskScriptType scriptType, string content)
    {
        Directory.CreateDirectory(DirectoryPath);

        string name = SanitizeBaseName(baseName);
        string extension = ExtensionOf(scriptType);
        string fileName = name + extension;

        int suffixIndex = 2;
        while (File.Exists(GetPath(fileName)))
        {
            fileName = $"{name} ({suffixIndex++}){extension}";
        }

        WriteContentUnchecked(fileName, content);

        var info = new FileInfo(GetPath(fileName));
        return new ScriptEntry(info.Name, scriptType, info.Length, info.LastWriteTime);
    }

    public string ReadContent(string fileName)
    {
        string path = GetPath(fileName);

        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"脚本文件不存在：{fileName}", path);
        }

        byte[] bytes = File.ReadAllBytes(path);

        // 有 BOM 的按 BOM 来；没 BOM 的先试严格 UTF-8，不合法再按 GBK 兜底
        // （.bat 现在就是 GBK，从记事本存成 ANSI 的 .ps1 也能读对）
        string text = DetectAndDecode(bytes);

        // 批处理：交给界面/模型时统一用 LF。
        // 写回磁盘时 <see cref="FormatForDisk"/> 会再转成 CRLF —— 两边各自用自己合适的换行。
        return TypeOf(fileName) == TaskScriptType.Batch ? text.Replace("\r\n", "\n") : text;
    }

    public void WriteContent(string fileName, string content)
    {
        Directory.CreateDirectory(DirectoryPath);
        WriteContentUnchecked(fileName, content);
    }

    /// <summary>
    /// 重命名（不带扩展名的新名字）。类型变了也会换扩展名。
    /// 返回实际生效的新文件名。
    /// </summary>
    /// <remarks>
    /// 换扩展名时**必须按新编码重写一遍内容**：.ps1 是 UTF-8 BOM，.vbs 是 UTF-16 LE BOM，
    /// 只改文件名的话 WSH 会按 UTF-16 去读一段 UTF-8 字节，中文全变乱码。
    /// </remarks>
    public string Rename(string fileName, string? newBaseName, TaskScriptType scriptType)
    {
        string oldPath = GetPath(fileName);

        if (!File.Exists(oldPath))
        {
            throw new FileNotFoundException($"脚本文件不存在：{fileName}", oldPath);
        }

        string name = SanitizeBaseName(newBaseName);
        string extension = ExtensionOf(scriptType);
        string targetFileName = name + extension;

        if (string.Equals(targetFileName, fileName, StringComparison.OrdinalIgnoreCase))
        {
            return fileName;
        }

        int suffixIndex = 2;
        while (File.Exists(GetPath(targetFileName)))
        {
            targetFileName = $"{name} ({suffixIndex++}){extension}";
        }

        bool extensionChanged = !string.Equals(
            Path.GetExtension(fileName), extension, StringComparison.OrdinalIgnoreCase);

        // 先按旧编码读出来（此刻文件名还是旧的，编码由旧扩展名决定）
        string? content = extensionChanged ? ReadContent(fileName) : null;

        File.Move(oldPath, GetPath(targetFileName));

        if (content is not null)
        {
            WriteContentUnchecked(targetFileName, content);
        }

        return targetFileName;
    }

    public void Delete(string fileName)
    {
        string path = GetPath(fileName);

        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    public static bool IsScriptFile(string pathOrName)
    {
        string extension = Path.GetExtension(pathOrName);
        return KnownExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase);
    }

    public static TaskScriptType TypeOf(string fileName)
    {
        string extension = Path.GetExtension(fileName);

        if (string.Equals(extension, VbsExtension, StringComparison.OrdinalIgnoreCase))
        {
            return TaskScriptType.Vbs;
        }

        if (string.Equals(extension, BatchExtension, StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, CmdExtension, StringComparison.OrdinalIgnoreCase))
        {
            return TaskScriptType.Batch;
        }

        return TaskScriptType.PowerShell;
    }

    /// <summary>新建脚本用哪个扩展名。批处理统一建 .bat（.cmd 只在识别时接受）。</summary>
    public static string ExtensionOf(TaskScriptType scriptType) => scriptType switch
    {
        TaskScriptType.Vbs => VbsExtension,
        TaskScriptType.Batch => BatchExtension,
        _ => PowerShellExtension,
    };

    /// <summary>显示名 = 去扩展名的文件名。</summary>
    public static string ScriptBaseName(string fileName)
        => Path.GetFileNameWithoutExtension(fileName);

    /// <summary>
    /// 把用户输入的名字弄成能当文件名的样子：非法字符换下划线、去掉首尾空白、
    /// 限长 60 字符；全空时退回 "script"。
    /// </summary>
    public static string SanitizeBaseName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "script";
        }

        char[] invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(raw.Length);

        foreach (char ch in raw.Trim())
        {
            builder.Append(Array.IndexOf(invalid, ch) >= 0 ? '_' : ch);
        }

        string result = builder.ToString().Trim().TrimEnd('.');

        // Windows 不允许文件名为纯点号或以点结尾
        if (result.Length == 0 || result.All(static ch => ch == '.'))
        {
            return "script";
        }

        return result.Length > 60 ? result[..60] : result;
    }

    private void WriteContentUnchecked(string fileName, string content)
    {
        string path = GetPath(fileName);
        string text = FormatForDisk(fileName, content ?? "");
        File.WriteAllText(path, text, EncodingFor(fileName, text));
    }

    /// <summary>
    /// 落盘前的最后一道加工：<c>.bat</c> / <c>.cmd</c> 的换行统一成 <b>CRLF</b>，
    /// 顺手把明显坏掉的 <c>@echo off</c> 行修回来（比如从文档里复制时被插了 <c>//</c> 的
    /// <c>@//echo/ off</c>，它会被当成命令执行并报 <c>'//echo/' 不是内部或外部命令</c>）。
    ///
    /// <para>
    /// 换行这条是踩了三次才揪出来的真凶。粘贴来的脚本是 LF，原样落盘后 cmd 会把行切错 ——
    /// 行首的 <c>echo</c> 被啃掉一两个字母，剩下的半截（比如 <c>'cho'</c>）被当成命令名执行，
    /// 同时中文按错误的字节边界解码成一堆乱码。看着像编码问题，其实一个字节的编码都没错。
    /// </para>
    /// <para>
    /// cmd 只认 CRLF 作行边界，这是硬性要求，不是风格偏好。
    /// </para>
    /// </summary>
    internal static string FormatForDisk(string fileName, string content)
        => TypeOf(fileName) == TaskScriptType.Batch
            ? ToCrlf(FixUnattendedCommands(FixBrokenEchoOff(content ?? "")))
            : content;


    /// <summary>把任意换行（LF / CRLF / 裸 CR）统一成 CRLF，且不会重复叠 <c>\r</c>。</summary>
    internal static string ToCrlf(string text)
        => text.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n");

    /// <summary>有没有"裸 LF"（前面不是 CR 的换行）。用来判断旧文件要不要重写。</summary>
    internal static bool HasBareLf(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '\n')
            {
                continue;
            }

            if (i == 0 || text[i - 1] != '\r')
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 按扩展名挑编码：.ps1 要 UTF-8 with BOM，.vbs 要 UTF-16 LE with BOM。
    /// </summary>
    /// <remarks>批处理另有 <see cref="EncodingFor(string, string)"/>：它要看脚本内容才能定编码。</remarks>
    public static Encoding EncodingFor(string fileName) => TypeOf(fileName) switch
    {
        TaskScriptType.Vbs => new UnicodeEncoding(bigEndian: false, byteOrderMark: true),
        TaskScriptType.Batch => GbkEncoding.Instance,
        _ => new UTF8Encoding(encoderShouldEmitUTF8Identifier: true),
    };

    /// <summary>
    /// 落盘编码。<b>批处理按脚本自己声明的代码页走</b>，不替用户决定：
    /// </summary>
    /// <remarks>
    /// <para>
    /// 脚本里写了 <c>chcp 65001</c> → 按 <b>UTF-8 无 BOM</b> 存。用户这么写就是想用 UTF-8，
    /// 强行转成 GBK 会让"GBK 字节 + 65001 代码页"打架，中文整片变 ▯。
    /// </para>
    /// <para>
    /// 没写 chcp（或写的就是 936）→ 按 <b>GBK</b> 存，执行时外层钉死 <c>chcp 936</c>。
    /// 这是最稳的组合：实测 GBK 文件 + chcp 936 全对，UTF-8 文件 + chcp 65001 在中文行多时
    /// 会因字节偏移漂移而啃掉行首。
    /// </para>
    /// <para>
    /// 两种都不会带 BOM —— cmd 不跳过 BOM，带 BOM 的 .bat 首行必然不是命令。
    /// </para>
    /// </remarks>
    public static Encoding EncodingFor(string fileName, string content) => TypeOf(fileName) switch
    {
        TaskScriptType.Vbs => new UnicodeEncoding(bigEndian: false, byteOrderMark: true),
        TaskScriptType.Batch => DeclaresChcp(content, 65001)
            ? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
            : GbkEncoding.Instance,
        _ => new UTF8Encoding(encoderShouldEmitUTF8Identifier: true),
    };


    /// <summary>
    /// 把磁盘上的字节解成文本：有 BOM 按 BOM；没 BOM 先按严格 UTF-8 试，
    /// 不合法再按 GBK(936) 兜底（GBK 的 .bat、记事本存的 ANSI .ps1 都能读对）。
    /// </summary>
    public static string DecodeBytes(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        return ScriptOutputDecoder.Decode(bytes);
    }

    /// <summary>
    /// 把脚本库里的批处理文件修成"在本程序里一定能跑"的形态，返回被改动的文件名。
    ///
    /// <para>
    /// 只修下面这几样，全都是**明确会让 cmd 报错**的问题，不是风格偏好：
    /// </para>
    /// <para>
    /// ① <b>坏掉的 <c>@echo off</c> 行</b>：从文档里复制时容易变成 <c>@//echo/ off</c>，
    /// 这行会被当成命令执行并报 <c>'//echo/' 不是内部或外部命令</c>，而且 <c>@echo off</c>
    /// 没生效，后面每行都被回显，输出一片混乱。详见 <see cref="FixBrokenEchoOff"/>。
    /// </para>
    /// <para>
    /// ② <b>BOM</b>：cmd 不跳过 <c>EF BB BF</c>，首行变成 <c>﻿@echo off</c>，
    /// 报 <c>'?@echo' not recognized</c>。
    /// </para>
    /// <para>
    /// ③ <b>换行</b>：cmd 只认 CRLF 作行边界，LF-only 会把行切错，行首被啃掉一两个字母。
    /// </para>
    /// <para>
    /// ④ <b>编码</b>：跟着脚本自己的 <c>chcp</c> 声明走 —— 写了 <c>chcp 65001</c> 就存 UTF-8，
    /// 没写就存 GBK。见 <see cref="EncodingFor(string, string)"/>。这样既不改用户的代码页行，
    /// 也不会出现"GBK 字节 + 65001 代码页"互相打架导致中文整片变 ▯。
    /// </para>
    /// <para>
    /// <b>幂等</b>：已经合规的文件不会被反复重写。
    /// </para>
    /// </summary>
    public List<string> NormalizeBatchScripts()
    {
        List<string> changed = [];

        if (!Directory.Exists(DirectoryPath))
        {
            return changed;
        }

        foreach (string path in Directory.EnumerateFiles(DirectoryPath))
        {
            string fileName = Path.GetFileName(path);

            if (NormalizeBatchScript(fileName))
            {
                changed.Add(fileName);
            }
        }

        return changed;
    }

    /// <summary>
    /// 对<b>单个</b>批处理脚本做同样的一组修正，返回是否真的改了文件。
    /// 启动时批量跑一遍，任务执行前再跑一遍（保证刚改过的脚本也能被兜住）。
    /// </summary>
    public bool NormalizeBatchScript(string fileName)
    {
        if (TypeOf(fileName) != TaskScriptType.Batch)
        {
            return false;
        }

        string path = GetPath(fileName);
        byte[] bytes;

        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch
        {
            return false;   // 被占用 / 权限问题：下次再说
        }

        if (bytes.Length == 0)
        {
            return false;
        }

        // UTF-16 的 .bat 极罕见，而且 cmd 根本跑不了；不做半吊子转换，留给用户自己处理
        if (bytes.Length >= 2
            && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)))
        {
            return false;
        }

        bool hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;

        string text = DecodeBytes(bytes);
        string fixedText = FixUnattendedCommands(FixBrokenEchoOff(text));
        bool needCrlf = HasBareLf(fixedText);

        Encoding targetEncoding = EncodingFor(fileName, fixedText);
        string onDisk = needCrlf ? ToCrlf(fixedText) : fixedText;

        // 内容变了、换行要改、BOM 要去掉、或编码与声明不一致 —— 任一成立才重写
        bool contentChanged = !string.Equals(fixedText, text, StringComparison.Ordinal);
        bool encodingMismatch = hasBom || !MatchesEncoding(bytes, targetEncoding);

        if (!contentChanged && !needCrlf && !encodingMismatch)
        {
            return false;
        }

        try
        {
            File.WriteAllText(path, onDisk, targetEncoding);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 修掉被改坏的 <c>@echo off</c> 行 —— 从文档/网页复制脚本时常见
    /// <c>@//echo/ off</c>、<c>@ echo off</c> 之类。
    ///
    /// <para>
    /// 这种行 cmd 会当成命令名执行，报 <c>'//echo/' 不是内部或外部命令</c>；
    /// 更麻烦的是 <c>@echo off</c> 因此没生效，脚本每一行都被回显，屏幕上全是
    /// <c>C:\&gt;echo ...</c> 之后才跟一句真实输出，看着像"整个脚本都乱了"。
    /// </para>
    /// <para>
    /// 判据收得很紧：只看前几行、必须以 <c>@</c> 开头、必须同时含 <c>echo</c> 和 <c>off</c>、
    /// 且总长不超过 20 字符。满足就是这一行写坏了，替换成标准的 <c>@echo off</c>。
    /// 别的任何行都不碰。
    /// </para>
    /// </summary>
    internal static string FixBrokenEchoOff(string text)
    {
        if (string.IsNullOrEmpty(text) || text.IndexOf('@') < 0)
        {
            return text;
        }

        string[] lines = text.Split('\n');

        // 只看前 3 行：@echo off 正常就在第一行
        int scanCount = Math.Min(3, lines.Length);

        for (int i = 0; i < scanCount; i++)
        {
            string trimmed = lines[i].Trim().TrimEnd('\r');

            if (trimmed.Length == 0 || trimmed.Length > 20 || trimmed[0] != '@')
            {
                continue;
            }

            // 已经是对的（@echo off / @echo on）就别碰
            if (trimmed.Equals("@echo off", StringComparison.OrdinalIgnoreCase)
                || trimmed.Equals("@echo on", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (trimmed.Contains("echo", StringComparison.OrdinalIgnoreCase)
                && trimmed.EndsWith("off", StringComparison.OrdinalIgnoreCase))
            {
                bool hadCr = lines[i].EndsWith('\r');
                lines[i] = "@echo off" + (hadCr ? "\r" : "");
                return string.Join('\n', lines);
            }
        }

        return text;
    }

    /// <summary>
    /// 把"后台跑不了"的命令换成语义等价、能跑的写法。目前只管 <c>timeout</c>。
    ///
    /// <para>
    /// <b>为什么必须换</b>：MuAuto 执行脚本时要把 stdin 重定向并立刻关闭（否则 <c>pause</c>
    /// 会等一个永远不会有人敲的键盘，任务永远卡在"执行中"）。而 <c>timeout</c> 和
    /// <c>choice</c> 会检测输入句柄，只要发现被重定向就立刻报
    /// <c>Input redirection is not supported</c> 并以退出码 1 结束 ——
    /// 用户看到的就是"明明双击能跑，任务里就是失败"。这是 Windows 的硬限制，
    /// 换代码页、改编码、改换行都救不了。
    /// </para>
    /// <para>
    /// <b>为什么能直接换</b>：<c>timeout /t N</c> 的唯一作用就是静默等 N 秒，
    /// <c>ping -n (N+1) 127.0.0.1 &gt;nul</c> 是等 N 秒的等价写法（ping 第一发立刻、之后每秒一发），
    /// 而且同样不产生任何输出。语义完全一致，用户不必知道这件事。
    /// </para>
    /// <para>
    /// <c>timeout</c> 不带 <c>/t</c>（或 <c>/t 0</c>）是"等按键"，没有等价写法，保持原样不动，
    /// 交给 <see cref="FindUnattendedHostileCommands"/> 提示。
    /// </para>
    /// </summary>
    internal static string FixUnattendedCommands(string text)
    {
        if (string.IsNullOrEmpty(text) || text.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) < 0)
        {
            return text;
        }

        string[] lines = text.Split('\n');
        bool touched = false;

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            string trimmed = line.TrimStart();

            if (trimmed.Length == 0)
            {
                continue;
            }

            // 注释行不管
            if (trimmed.StartsWith("rem", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("::", StringComparison.Ordinal))
            {
                continue;
            }

            int space = trimmed.IndexOfAny([' ', '\t']);
            string command = (space < 0 ? trimmed : trimmed[..space]).TrimEnd('\r');

            if (!command.Equals("timeout", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            int seconds = ParseTimeoutSeconds(trimmed);

            if (seconds <= 0)
            {
                continue;   // 等按键那种，没有等价替换
            }

            string indent = line[..(line.Length - trimmed.Length)];
            bool hadCr = line.EndsWith('\r');
            lines[i] = $"{indent}ping -n {seconds + 1} 127.0.0.1 >nul" + (hadCr ? "\r" : "");
            touched = true;
        }

        return touched ? string.Join('\n', lines) : text;
    }

    /// <summary>从 <c>timeout /t 5 /nobreak</c> 里取出 5（支持 <c>/t:5</c>）。取不到返回 0。</summary>
    private static int ParseTimeoutSeconds(string commandLine)
    {
        string[] parts = commandLine.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);

        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i].TrimEnd('\r');
            string? value = null;

            if (part.Equals("/t", StringComparison.OrdinalIgnoreCase))
            {
                value = i + 1 < parts.Length ? parts[i + 1].TrimEnd('\r') : null;
            }
            else if (part.StartsWith("/t:", StringComparison.OrdinalIgnoreCase))
            {
                value = part[3..];
            }

            if (value is not null
                && int.TryParse(value, out int seconds)
                && seconds is > 0 and <= 3600)
            {
                return seconds;
            }
        }

        return 0;
    }

    /// <summary>磁盘上的字节是不是"就是这个编码"（用来判断要不要重写）。</summary>
    private static bool MatchesEncoding(byte[] bytes, Encoding target)
    {
        if (target is UTF8Encoding)
        {
            return IsStrictUtf8(bytes);
        }

        // GBK 目标：只要不是合法 UTF-8 且含非 ASCII，就认为已经是 GBK 了
        foreach (byte b in bytes)
        {
            if (b >= 0x80)
            {
                return !IsStrictUtf8(bytes);
            }
        }

        return true;   // 纯 ASCII 在两种编码里字节相同
    }

    /// <summary>
    /// 执行前体检：把"在这个执行环境里注定出问题"的地方翻译成人话。返回给日志用。
    ///
    /// <para>
    /// <b>只提示，不改脚本</b>。改脚本内容属于改用户逻辑（比如 timeout 换成 ping 会改变
    /// 脚本行为），那是用户该决定的事；而编码 / 换行这类"格式"问题已经在
    /// <see cref="NormalizeBatchScripts"/> 里直接修好了。
    /// </para>
    /// </summary>
    public List<string> FindBatchPitfalls(string fileName)
    {
        List<string> warnings = [];

        foreach ((int Line, string Command, string Advice) item in FindUnattendedHostileCommands(ReadContent(fileName)))
        {
            warnings.Add($"第 {item.Line} 行 {item.Command} —— {item.Advice}");
        }

        return warnings;
    }

    /// <summary>磁盘上的脚本是不是 UTF-8（含带 BOM 的）。纯 ASCII 也算 UTF-8。</summary>
    public static bool IsUtf8File(string path)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(path);

            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                return true;
            }

            return bytes.Length == 0 || IsStrictUtf8(bytes);
        }
        catch
        {
            return false;
        }
    }


    /// <summary>脚本里有没有"切到指定代码页"的 chcp 命令（忽略大小写、行首空白、已被注释的行）。</summary>
    public static bool DeclaresChcp(string text, int codePage)
    {
        if (string.IsNullOrEmpty(text) || text.IndexOf("chcp", StringComparison.OrdinalIgnoreCase) < 0)
        {
            return false;
        }

        string prefix = "chcp " + codePage.ToString(System.Globalization.CultureInfo.InvariantCulture);

        foreach (string line in text.Replace("\r\n", "\n").Split('\n'))
        {
            string trimmed = line.TrimStart();

            // rem / :: 开头的注释行不算
            if (trimmed.StartsWith("rem", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("::", StringComparison.Ordinal))
            {
                continue;
            }

            // chcp 65001 / chcp 65001>nul / CHCP 65001 >nul 都算；chcp 650012 不算
            if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                string tail = trimmed[prefix.Length..].TrimStart();

                if (tail.Length == 0 || !char.IsDigit(tail[0]))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// 找出"在无人值守执行时注定出问题"的命令，返回（行号, 命令, 建议）。
    ///
    /// <para>
    /// MuAuto 跑脚本时必须重定向并关闭 stdin —— 否则 <c>pause</c> 会等一个永远不会
    /// 有人敲的键盘，任务永久卡在"执行中"。代价是依赖控制台输入的命令用不了：
    /// <c>timeout</c> / <c>choice</c> 会直接报「不支持输入重新定向」并使脚本以非 0 退出。
    /// 这句话对用户毫无意义，所以执行前先翻译成人话。
    /// </para>
    /// <para>
    /// 只做提示，不改用户脚本 —— 偷偷改内容比报错更让人困惑。
    /// </para>
    /// </summary>
    public static List<(int Line, string Command, string Advice)> FindUnattendedHostileCommands(string content)
    {
        List<(int, string, string)> found = [];

        if (string.IsNullOrWhiteSpace(content))
        {
            return found;
        }

        string[] lines = content.Replace("\r\n", "\n").Split('\n');

        for (int i = 0; i < lines.Length; i++)
        {
            string trimmed = lines[i].TrimStart();

            if (trimmed.Length == 0 || trimmed[0] == ':' || trimmed[0] == '@')
            {
                // 空行、标签、@echo 这类不处理；@ 开头的（如 @echo）没有交互语义
                if (trimmed.Length == 0 || trimmed[0] == ':')
                {
                    continue;
                }

                trimmed = trimmed[1..].TrimStart();
            }

            // 注释：rem / :: 开头（:: 上面已经当标签跳过了）
            if (trimmed.StartsWith("rem", StringComparison.OrdinalIgnoreCase)
                && (trimmed.Length == 3 || char.IsWhiteSpace(trimmed[3])))
            {
                continue;
            }

            int space = trimmed.IndexOf(' ');
            string command = (space < 0 ? trimmed : trimmed[..space]).TrimEnd('\r');
            string rest = space < 0 ? "" : trimmed[(space + 1)..];

            switch (command.ToLowerInvariant())
            {
                // timeout 已经由 ScheduledTaskRunner 的 shims 垫片自动接管兼容，不需要再报警

                case "choice":
                    found.Add((i + 1, "choice",
                        "choice 需要控制台按键，同样会失败。请改成按条件直接分支，别等用户按键"));
                    break;

                // pause 不上报：MuAuto 启动时就关掉了 stdin，pause 会立刻读到 EOF 继续往下走，
                // 不卡也不报错。为它每次都弹一条警告只会淹没真正的问题。

                case "set":
                    if (rest.TrimStart().StartsWith("/p", StringComparison.OrdinalIgnoreCase))
                    {
                        found.Add((i + 1, "set /p",
                            "set /p 会读到空值（stdin 已关闭）。请改成在脚本里写死默认值"));
                    }

                    break;
            }
        }

        return found;
    }

    private static bool IsStrictUtf8(byte[] bytes)
    {
        try
        {
            _ = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
                .GetString(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static string DetectAndDecode(byte[] bytes) => DecodeBytes(bytes);
}
