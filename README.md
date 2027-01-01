# PinyinHotkey v1.4.2 实验版

**在 Photoshop（PS）、Illustrator（AI）和 ZBrush里保持中文拼音输入法开启，也能正常使用 A–Z 单键快捷键。** 例如按 `V` 切换工具。点进文字编辑区域后，照常输入拼音。

> **系统要求：Windows 10 x64。** 目前仅在 Windows 10 上验证通过；**Windows 11 实测无法正常工作，暂不支持**。

## v1.4.2 实验内容

Photoshop 改用动态控件结构匹配。PS 2020 和 PS 2023 的两组 A/B 快照均通过离线回放，尚需真实按键验证。请先右键退出旧版托盘，再双击此目录的 `PinyinHotkey.exe`。两个版本共用单实例锁。验证步骤见 [使用说明](./使用说明.md)。

程序在可见选项栏和隐藏的 `PSCtlStorage` 中寻找同一结构的两组控件。按顺序分别为 `ComboBox、ComboBox、Edit、ComboBox、Edit、Edit`。三对下拉框 ID 必须一一对应，按编号排序的三个编辑框 ID 差值必须相同且两组不交叠。两次实测中的偏移量分别为 6 和 4。代码不指定具体控件编号或偏移量。

在两版样本中，较小的一组位于选项栏时正在编辑，较大的一组位于选项栏时仅选中了文字工具。其他版本仍需验证。出现多组候选、缺少配对组或选项栏不可用时优先保留原按键。

在本目录运行 `tests\run.cmd` 可检查 AI 及 PS 规则。PS 回放会读取上级目录 `Data_Diagnostics` 中的 `PinyinHotkey-20270101-111032.txt` 和 `PinyinHotkey-20270101-111615.txt`。测试不会启动 Photoshop，也不会发送按键。

## v1.4.1 更新

修复同一台电脑安装多个版本的 Illustrator 后，旧版本的单键快捷键可能失效的问题。程序根据前台 Illustrator 的主版本选择 COM 接口。AI 2023 使用 `Illustrator.Application.27`，AI 2025 使用 `Illustrator.Application.29`。不同进程的连接和重试计时相互独立。

用户已在 v1.4.1 上验证 AI 2023 和 AI 2025 分别运行及同时运行。v1.4.2 保留此逻辑。

## 项目背景

在中文环境下使用 PS 和 AI 等工具的时候，Shift 键的使用不可避免。这往往会导致从英文输入法切换到中文输入法，而使得 A–Z 等便捷的非组合快捷键失效。

我在此之前尝试许多方法，包括禁用 Shift 中英文切换、新增纯英文输入法等等，但都伴随着新的痛点，于是就有了这个工具。

## 场景适配

下表列出已实测的版本，实际适配不限于这些版本。我在室友电脑上的 AI 2026 版本也成功运行成功过。

| 应用或场景 | 实测版本 | 适配度 | 已验证的操作 |
| --- | --- | --- | --- |
| ZBrush | 2022 | 独立实验版已实测 | Shift 切换中英文后使用单键、连续按 B → S → T 选笔刷、SubTool 中文重命名、退出后的首键均通过。 |
| Photoshop | 2023（24.0.0.59） | 已实测 | `B`、`V`、`E` 等单键切换工具。点进文字层可输入中文，退出编辑后恢复快捷键。 |
| Illustrator | 2023（27.0.0）、2026 | 已实测 | 2023 验证了单键切换工具和中文文字编辑。2026 已在另一台电脑上运行成功。 |
| Windows 桌面、资源管理器 | Windows 10 | 已实测 | 桌面图标、资源管理器左侧导航树和右侧文件列表支持首字母定位。 |
| 控制面板 | Windows 10 | 已实测 | 首页和「程序和功能」列表支持首字母定位。 |
| 任务管理器 | Windows 10 | 部分适配 | 「进程」和「详细信息」列表已实测。便携版需在托盘启用任务管理器支持，服务版登录后自动启用。 |
| Windows 11 | — | 不支持 | 实测无法正常工作，请使用 Windows 10。 |

验证环境、各应用的具体版本及限制见[使用说明](./使用说明.md)。

## 下载与安装

解压本地实验包 `PinyinHotkey-v1.4.2-experimental-win-x64.zip`，建议先用便携托盘版测试。两种版本共用一个 EXE。便携托盘版直接双击 EXE；服务版使用包内提供的 `install-service.bat` / `uninstall-service.bat`，不需要单独运行 `.ps1` 文件。

### 便携托盘版

双击 `PinyinHotkey.exe` 即可运行，无需安装脚本。右键单击托盘图标，选择「退出」。

建议把 EXE 的**快捷方式**放进当前用户的启动文件夹。按 `Win + R`，输入 `shell:startup` 并回车，放入快捷方式后，程序会在每次登录时自动运行。 [微软的 Windows 启动应用说明](https://support.microsoft.com/en-us/windows/experience/startup-boot/configure-startup-applications-in-windows)

### Windows 服务版

一次安装，之后随系统启动。登录后自动启用任务管理器支持，日常无需操作托盘或确认管理员授权。

解压后双击 `install-service.bat`，在 Windows 授权提示中点「是」。脚本会自动请求管理员权限、注册服务并启动；完成后窗口会暂停并显示结果。

卸载时双击 `uninstall-service.bat`。两个批处理内部使用 Windows 自带的 PowerShell 执行安装/卸载逻辑，不需要单独运行 `.ps1` 文件。服务版只支持 Windows 10。

可在 Windows「服务」中启动或停止 `PinyinHotkey_Service`。

发布包的 EXE 尚未签名。服务安装需要管理员权限，安装前可检查附带的 SHA-256 校验值并核对仓库源码。

## 开发中的难点

### 中文输入法拦截 A–Z 单键快捷键的问题

`Route` 通过 `WH_KEYBOARD_LL` 接收按键。收到 `WM_KEYDOWN` 时，先筛出 A–Z，排除带 Shift、Ctrl、Alt 或 Win 的组合，再用 `GetGUIThreadInfo(0)` 取前台线程的 `hwndActive`、`hwndFocus` 和 `hwndCaret`。有插入符、焦点为空或窗口查询失败时，原按键继续走 `CallNextHookEx`。

自绘画布和自绘文本框可能在编辑时也返回空插入符，所以还要由 `Shortcut` 匹配应用和面板。命中后，程序向焦点窗口 `PostMessageW(WM_KEYDOWN)`，随消息带上虚拟键和原扫描码。只有投递成功才吞掉原按下事件。松开事件仍走原路径。 [按键入口和白名单源码](./PinyinHotkey.cs)

### ZBrush 2022 的快捷键与重命名

v1.4.0 新增 ZBrush 支持。程序在每次按键时确认前台主窗口属于 ZBrush.exe，焦点仍在主窗口，且没有可见的标准输入框。重命名框刚获得焦点时可能还没有插入符，因此同时检查焦点和子窗口。无需配置输入法或指定 ZBrush 安装目录。

### 多版本 Illustrator 共存时连接到错误版本的问题

安装 AI 2025 后，通用接口 `Illustrator.Application` 可能改指向新版本。即使只打开 AI 2023，按通用接口调用 `GetActiveObject` 也可能返回 `0x800401E3`。程序现在根据前台进程的 `Illustrator.exe` 文件主版本读取对应的 CLSID。仅当版本注册项缺失且通用接口的本地服务器路径与前台程序一致时，才使用通用接口。

每个 PID 独立查询。只有返回明确的非编辑状态，且焦点、窗口和前台进程依然匹配时才尝试转发。运行 `tests\run.cmd` 可以进行离线回归测试，无需启动 Adobe 软件。

### Photoshop 和 Illustrator 中难以区分选中文字工具和正在编辑文字的问题

| 应用 | 已验证的判据 | 容易误判的地方 |
| --- | --- | --- |
| Photoshop 2020、2023 | 确认焦点在主窗口或文档画布。比较选项栏与隐藏区的文字工具控件组，判断当前显示的是哪一组。 | 两种状态都可能没有系统插入符。首次使用、布局变化或控件尚未创建时可能无法配对。 |
| Illustrator 2023 | 前台类为 `illustrator`，焦点在主窗口，或焦点及其向上的窗口链命中 `OWL.Document`。工作线程按前台进程的文件主版本连接已运行的 Illustrator，调用 `DoJavaScript` 核对 `app.version` 并只读检查 `app.selection`。选区是 `TextRange`，或选区的父级是 `Story`，就把按键交给输入法。 | 仅选中文字对象和真正进入编辑时，窗口焦点、插入符和控件数量都可能一样。普通对象选区可以用快捷键。COM 失败、繁忙或超过 150 ms 时保留原按键。 |

### 普通权限下无法向任务管理器发送按键的问题

- **列表识别**。Windows 10 任务管理器的前台类为 `TaskManagerWindow`。「详细信息」用原生 `SysListView32`，父链为 `CtrlNotifySink → DirectUIHWND → NativeHWNDHost`。「进程」的焦点是 `DirectUIHWND`，需要找 ID 为 `30100` 的可见 `SysTabControl32`，用 `TCM_GETCURSEL` 查当前页，超时设为 15 ms。菜单打开、查询失败或页签未知时保留原按键。
- **权限对照**。普通权限在控制面板可读取同类列表的行数，却无法对高权限任务管理器读取行数或投递按键，实测错误码为 `5`。因此普通进程处理设计软件，高权限辅助进程只处理任务管理器。
- **服务版进程分工**。Windows 服务运行在 Session 0。安装脚本为指定账户注册两个交互式登录任务，分别以普通权限启动 `--service-desktop`，以及以最高可用权限启动 `--service-task-manager`。辅助进程确认同一会话内的桌面进程就绪后才安装钩子，服务停止后两个进程都会退出。 [服务源码](./PinyinHotkey_Service.cs) · [服务版安装脚本](./install-service.bat)

## 给开发者的应用适配建议

1. **先采样再加规则。** 用 `GetGUIThreadInfo` 取焦点与插入符，用 `GetClassName`、`GetParent`、`IsWindowVisible` 和 `GetDlgCtrlID` 记录窗口类、父链和可见控件 ID。至少比较普通操作、仅选中文字工具、正在输入文字、退出编辑、搜索或重命名这几种状态。可在进入和退出编辑后各停留 3 秒，对比两种状态。
2. **在 `Shortcut` 写可复现的白名单。** 用前台窗口类和焦点父链限定范围，再选能区分编辑态的可见控件或应用状态。如果原生信号一样，先找应用自己的只读接口。跨进程查询设超时，取不到结果就保留原按键。
3. **用物理键盘回归。** 保持拼音处于中文模式，分别测试空闲单键、候选窗中按 `Esc`、退出文字编辑后的第一键、再次点入文字、搜索重命名和原有组合键。记录软件版本、输入法及工作区，方便在另一台电脑复测。

## 从源码构建

在 Windows x64 上使用 .NET Framework 4.x 自带的 C# 编译器。在仓库根目录运行：

```powershell
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /target:winexe /platform:x64 /optimize+ /r:System.ServiceProcess.dll,Microsoft.CSharp.dll PinyinHotkey.cs PinyinHotkey_Service.cs
```

## 许可证

PinyinHotkey 采用 [MIT 许可证](./LICENSE)。
