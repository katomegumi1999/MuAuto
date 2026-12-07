# 第三方组件与许可

MuAuto 使用了以下开源组件。分发二进制时请保留本文件及对应许可证文本。

## NuGet 依赖

| 组件 | 版本 | 许可证 | 项目地址 |
|---|---|---|---|
| Avalonia | 12.1.6 | MIT | <https://github.com/AvaloniaUI/Avalonia> |
| Avalonia.Desktop | 12.1.6 | MIT | <https://github.com/AvaloniaUI/Avalonia> |
| Avalonia.Themes.Fluent | 12.1.6 | MIT | <https://github.com/AvaloniaUI/Avalonia> |
| Avalonia.Fonts.Inter | 12.1.6 | MIT | <https://github.com/AvaloniaUI/Avalonia> |
| AvaloniaUI.DiagnosticsSupport | 2.2.3 | MIT | <https://github.com/AvaloniaUI/Avalonia> |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | <https://github.com/CommunityToolkit/dotnet> |

`AvaloniaUI.DiagnosticsSupport` 仅在 Debug 构建中引入，发布版不包含。

## 字体

`Avalonia.Fonts.Inter` 内嵌的 **Inter** 字体以 SIL Open Font License 1.1 授权：

- 许可证全文：<https://openfontlicense.org>
- 项目地址：<https://github.com/rsms/inter>

## MIT 许可证文本

上述 MIT 组件均适用以下许可条款（版权归各组件作者所有）：

```text
Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```
