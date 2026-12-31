# MuAuto

Windows 本地键鼠动作录制与自动回放工具，使用 .NET 11 + Avalonia 12 构建，支持 Native AOT 单文件发布。

## 功能

- **宏录制与自动回放**：录制鼠标移动、左/中/右键、滚轮和键盘按键按下/抬起，按原始时间间隔循环回放
- **自然化轨迹**：贝塞尔曲线 / 随机轨迹、随机移动速度、随机延迟、落点抖动
- **循环控制**：循环次数、无限循环、循环间隔、整体回放倍速（0.5x / 1.0x / 1.5x）
- **极速鼠标连点器**：目标坐标、每轮点击次数、点击间隔、循环间隔
- **全局热键**：默认 F6 开始/停止录制、F7 开始/停止回放、F8 紧急停止，均可自定义
- **延时启动**：延时录制 / 延时回放，支持任意秒数并自动换算成时 / 分 / 天
- **悬浮面板**：回放时隐藏主窗口，通过置顶悬浮面板控制
- **最小进程模式**：窗口长时间在后台空闲时自动停掉界面定时器，降低资源占用
- **脚本库**：管理 `.bat` / `.cmd` / `.ps1` / `.vbs` 脚本，自动处理编码与换行
- **定时任务**：一次性 / 每天 / 每周 / 固定间隔执行脚本，支持超时、停止与运行状态显示
- **自适应界面**：主窗口按屏幕 DPI 缩放比例与工作区自动调整尺寸，窄窗口自动切为单列布局
- **开机自启**：设置页一键开启 / 关闭，写入当前用户注册表 Run 项，无需管理员权限
- **纯本地**：配置、录制文件、日志全部保存在本地，程序不发起网络请求

## 系统要求

- Windows 10 / 11（x64）
- 从源码构建需要 **.NET 11 SDK**（项目目标框架为 `net11.0-windows`）
- 运行发布版无需安装 .NET 运行时

## 构建

```bash
# 开发构建
dotnet build -c Debug

# 发布（Native AOT、自包含、单文件）
dotnet publish -c Release -r win-x64 -p:PublishSingleFile=true
```

产物位于 `bin/Release/net11.0-windows/publish/win-x64/`。

> `MuAuto.csproj` 中包含一个自定义 MSBuild Target，用于修正 .NET 11 SDK 下 Avalonia 资源注入顺序（否则 AOT 产物会缺少预编译 XAML）。请勿删除。

## 内置自检

程序自带一套 `--verify` 自检，覆盖热键解析、轨迹生成、JSON 序列化、配置、界面结构、定时任务、脚本编码、批处理执行与停止等场景：

```bash
MuAuto.exe --verify
```

全部通过时输出 `[Verification] ALL TESTS PASSED SUCCESSFULLY!`，退出码为 0；失败时退出码为 1 并打印失败断言。

## 项目结构

```text
Program.cs                    应用入口、单实例、全局异常日志、自检调度、Avalonia 初始化
Verification/                 内置自检（按测试域拆分的 partial Program）
  VerifyCoreTests.cs            热键 / 轨迹 / JSON / 配置 / Jitter
  VerifyRuntimeTests.cs         XAML 与 AOT、暂停闸门、录制清理、启动诊断、延时
  VerifyUiLayoutTests.cs        界面结构、响应式布局、绑定类型、真窗口绑定
  VerifyUiFeatureTests.cs       掩码日期时间、关于页、时分秒/年月日输入
  VerifyScheduledTaskTests.cs   定时任务时间计算、到点判定与状态
  VerifyScriptTests.cs          脚本库、任务与脚本解耦、勾选管理
  VerifyMinimalModeTests.cs     最小进程模式
  VerifyBatchScriptTests.cs     批处理脚本
  VerifyStopExecutionTests.cs   脚本卡住与停止执行
ViewModels/                   MVVM 视图模型
Views/                        Avalonia 窗口与界面
Controls/                     自定义控件
Mouse/                        轨迹生成与键鼠动作模型
Services/                     配置、录制、回放、热键、脚本库、定时任务等
Windows/                      Win32 互操作
Models/                       数据模型与 JSON 源生成上下文
Assets/                       图标等资源
```

## 数据与隐私

程序不联网，所有文件都在 exe 同目录：

- `config.json`：程序设置
- `recordings/`：录制的动作文件（`record_*.json`）
- 脚本文件与 `crash.log` 等日志

卸载时直接删除整个程序目录即可，不留后台服务；仅在开启「开机自启」时写入当前用户注册表 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`（取消勾选即删除该项）。

## 第三方组件与许可

详见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。主要依赖：

- Avalonia 12.1.6（MIT）
- CommunityToolkit.Mvvm 8.4.2（MIT）
- Inter 字体（SIL Open Font License 1.1）

## ⚠️ 风险提示

使用前请仔细阅读：

1. **可能违反平台规则**：本工具会模拟真实鼠标与键盘输入。在游戏、电商、社交平台等场景使用，可能被判定为外挂、脚本或作弊，导致账号被警告、封禁或追责。请先确认目标软件的用户协议是否允许自动化操作。
2. **禁止违法违规用途**：不得用于刷单、抢购、恶意点击、绕过风控、诈骗等违反法律法规或平台规则的行为。
3. **坐标依赖**：录制回放按屏幕绝对坐标执行。更换分辨率、缩放比例（DPI）、显示器或窗口位置后，动作可能点错位置，执行前请先小范围测试。
4. **使用后果自负**：作者不对使用本工具造成的账号封禁、数据丢失、财产损失或其他后果承担责任。
5. **紧急停止**：默认按 `F8` 可立即停止录制或回放，请提前确认热键可用。

## 反馈

- 作者：沐洵羽
- B 站：<https://space.bilibili.com/192158726>

## 许可证

[MIT](LICENSE)
