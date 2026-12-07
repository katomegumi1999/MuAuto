using System;
using System.Text;
using MuAuto.Windows;

namespace MuAuto.Services;

/// <summary>
/// 脚本输出的"猜编码"解码器。
///
/// <para>
/// 脚本输出没有可靠的编码声明：MuAuto 自己建的 .bat 是 UTF-8 无 BOM，
/// 但用户从别处拷进来 / 导入的 .bat 很可能是 GBK，PowerShell 的输出又可能是别的编码。
/// 两种都得能看，否则日志里就是一堆问号 —— 而且会让人误以为是"脚本没跑"。
/// </para>
///
/// <para>
/// 顺序：先用<b>严格</b> UTF-8 解码（出错就抛，不静默替换），成功即认定 UTF-8；
/// 失败则按 <b>GBK（936）</b>走 Win32 转码。因为 GBK 字节几乎必然不是合法 UTF-8，
/// 而合法的 UTF-8 中文被误判成 GBK 的概率极低，这个判别顺序足够稳。
/// </para>
/// <para>
/// 兜底写死 936 而不是 CP_ACP：踩过 —— 目标机器上 ACP 未必是 936，
/// 跟着 ACP 走就会在"ACP=UTF-8"的机器上把 GBK 输出解成乱码。脚本统一是 GBK，解码也统一 936。
/// </para>
/// </summary>
public static class ScriptOutputDecoder
{
    /// <summary>严格模式：遇到非法字节序列抛 <see cref="DecoderFallbackException"/>，不静默替换成 U+FFFD。</summary>
    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static string Decode(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return "";
        }

        // 我们按字节限量抓输出，结尾很可能正好切在一个多字节字符中间。
        // 这种情况不该整段退化成 ANSI —— 逐字节回退最多丢 3 个字节（UTF-8 最长 4 字节）。
        for (int trim = 0; trim < 4 && trim < bytes.Length; trim++)
        {
            try
            {
                return StrictUtf8.GetString(bytes, 0, bytes.Length - trim);
            }
            catch (DecoderFallbackException)
            {
                // 继续多丢一个字节再试
            }
        }

        return DecodeAnsi(bytes);
    }

    private static string DecodeAnsi(byte[] bytes)
    {
        try
        {
            uint codePage = GbkEncoding.ActiveCodePage;
            int needed = NativeMethods.MultiByteToWideChar(codePage, 0, bytes, bytes.Length, null, 0);
            if (needed > 0)
            {
                char[] buffer = new char[needed];
                int written = NativeMethods.MultiByteToWideChar(codePage, 0, bytes, bytes.Length, buffer, needed);
                if (written > 0)
                {
                    return new string(buffer, 0, written);
                }
            }
        }
        catch
        {
            // 落到下面的宽松解码
        }

        // 最后兜底：宽松 UTF-8（会带替换字符，但至少不丢结构）
        return Encoding.UTF8.GetString(bytes);
    }
}
