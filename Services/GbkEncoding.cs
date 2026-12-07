using System;
using System.Text;
using MuAuto.Windows;

namespace MuAuto.Services;

/// <summary>
/// GBK（代码页 936）编码器，专门给批处理脚本用。
///
/// <para>
/// <b>为什么 .bat 必须是 GBK：</b>cmd.exe 解析批处理文件时按**字节**读、按**当前代码页**
/// 把字节换算成字符位置（它靠这个记住行首偏移）。UTF-8 的中文一个字占 3 字节，换算就对不上，
/// 累积几行之后行首被削掉 —— 于是 <c>'cho' is not recognized</c>、
/// <c>'??出信息成功' is not recognized</c>（`echo 输` 被吃掉，剩下的半截当命令名）。
/// 实测 12 行较长的中文：UTF-8 无论怎么设代码页都会错位，GBK + 936 全程稳定。
/// </para>
///
/// <para>
/// <b>为什么写死 936、不用 CP_ACP：</b>踩过。上一版用系统 ANSI（CP_ACP）写文件，
/// 在"ACP 被改成 UTF-8 / 或根本不是 936"的机器上，写出来实际是 UTF-8 字节，
/// 于是又回到错位 + 全乱码。所以文件编码和 cmd 代码页**两头都钉死 936**：
/// 文件用本类写，执行时外层 <c>chcp 936</c> 兜住（见 ScheduledTaskRunner）。
/// </para>
///
/// <para>
/// .NET 这边拿不到 GBK：项目开了 <c>InvariantGlobalization</c>，<c>Encoding.GetEncoding(936)</c>
/// 直接抛 NotSupportedException，只能走 Win32。
/// </para>
/// </summary>
public sealed class GbkEncoding : Encoding
{
    public static readonly GbkEncoding Instance = new();

    /// <summary>简体中文代码页。</summary>
    public const uint GbkCodePage = 936;

    /// <summary>系统没装 936 时的退路：跟随系统 ANSI（会丢中文，但好过把文件写成空的）。</summary>
    private const uint CpAcpFallback = 0;

    private static readonly Lazy<uint> ResolvedCodePage = new(ProbeCodePage);

    /// <summary>实际可用的代码页：正常是 936，没装中文支持时退化成 CP_ACP。</summary>
    public static uint ActiveCodePage => ResolvedCodePage.Value;

    /// <summary>ANSI/GBK 没有 BOM 这种东西，写文件时必须是空的。</summary>
    public override byte[] GetPreamble() => [];

    public override byte[] GetBytes(string s) => Encode(s);

    public override string GetString(byte[] bytes, int index, int count) => Decode(bytes, index, count);

    public override int GetByteCount(char[] chars, int index, int count)
        => Encode(new string(chars, index, count)).Length;

    public override int GetBytes(char[] chars, int charIndex, int charCount, byte[] bytes, int byteIndex)
    {
        byte[] encoded = Encode(new string(chars, charIndex, charCount));
        Array.Copy(encoded, 0, bytes, byteIndex, encoded.Length);
        return encoded.Length;
    }

    public override int GetCharCount(byte[] bytes, int index, int count) => Decode(bytes, index, count).Length;

    public override int GetChars(byte[] bytes, int byteIndex, int byteCount, char[] chars, int charIndex)
    {
        string decoded = Decode(bytes, byteIndex, byteCount);
        decoded.CopyTo(0, chars, charIndex, decoded.Length);
        return decoded.Length;
    }

    // 一个 UTF-16 字符最多落到 3 个 GBK 字节，留点余量
    public override int GetMaxByteCount(int charCount) => (charCount * 3) + 4;

    public override int GetMaxCharCount(int byteCount) => byteCount + 4;

    /// <summary>
    /// 试一下 936 到底能不能用（英文系统可能没装中文代码页）。
    /// 判断方式：拿「中文」两个字转一次，成功就说明可用。
    /// </summary>
    private static uint ProbeCodePage()
    {
        try
        {
            char[] probe = "中文".ToCharArray();
            int needed = NativeMethods.WideCharToMultiByte(
                GbkCodePage, 0, probe, probe.Length, null, 0, null, null);

            return needed >= 4 ? GbkCodePage : CpAcpFallback;
        }
        catch
        {
            return CpAcpFallback;
        }
    }

    private static byte[] Encode(string text)
    {
        if (text.Length == 0)
        {
            return [];
        }

        char[] source = text.ToCharArray();

        int needed = NativeMethods.WideCharToMultiByte(ActiveCodePage, 0, source, source.Length, null, 0, null, null);
        if (needed <= 0)
        {
            return [];
        }

        byte[] buffer = new byte[needed];
        int written = NativeMethods.WideCharToMultiByte(
            ActiveCodePage, 0, source, source.Length, buffer, needed, null, null);

        if (written > 0 && written < needed)
        {
            Array.Resize(ref buffer, written);
        }

        return written > 0 ? buffer : [];
    }

    private static string Decode(byte[] bytes, int index, int count)
    {
        if (count <= 0)
        {
            return "";
        }

        byte[] source = bytes;
        if (index != 0 || count != bytes.Length)
        {
            source = new byte[count];
            Array.Copy(bytes, index, source, 0, count);
        }

        int needed = NativeMethods.MultiByteToWideChar(ActiveCodePage, 0, source, source.Length, null, 0);
        if (needed <= 0)
        {
            return "";
        }

        char[] buffer = new char[needed];
        int written = NativeMethods.MultiByteToWideChar(ActiveCodePage, 0, source, source.Length, buffer, needed);

        return written > 0 ? new string(buffer, 0, written) : "";
    }
}
