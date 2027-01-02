# NO MORE STEAM RESETS

**BetterLuaTools** 是 LuaTools 1.3.4 的分支，面向 **Steam 大屏幕模式（GamepadUI）** 和桌面端：**添加、移除和修复游戏都无需重启 Steam。**

---

## 最重要的四件事

### 1. NO MORE STEAM RESETS
直接在 **大屏幕模式的游戏页面**（或商店弹窗）添加或移除 LuaTools 游戏。借助打好补丁的 **BetterSteamTools**（`v1.1.1-btl` 热添加 / 热移除），游戏会立即出现在库中并开始安装 - **无需重启 Steam，无需重置大屏幕模式**。支持大屏幕模式和桌面端，支持手柄（D-pad / A / B）。

### 2. 新功能：BetterOnlineFix，在你的电脑上制作联机修复
游戏没有联机修复，或者找到的修复无效？**BetterOnlineFix** 可一键在你自己的电脑上制作一个，作为 online-fix 的替代方案。

- **它查看的是游戏本身，而不是名单。** 它会读取游戏文件来判断联机方式，因此只要兼容，**新游戏也能支持**。
- **适用于** 房间位于 **Steam**、**Epic**（64 位）或 **Photon**（Unity，64 位）的游戏。
- **一起游玩：** 所有人都应用它，并使用相同的游戏版本，然后像平常一样通过 Steam 邀请好友。
- **随时可以撤销：** 原始文件会保留，**还原** 即可恢复。
- **位置：** 游戏页面的 **修复** 按钮，列表最后一项。

这是新功能，可能并不适用于所有游戏；存在疑问时，其说明会注明。带有反作弊或使用工作室自有服务器房间的游戏不会提供此选项。

### 3. 完整支持大屏幕模式，无需重置
使用手柄即可添加、安装、移除和修复游戏，**无需离开大屏幕模式，也无需重启 Steam**。游戏页面的 **修复** 按钮提供：修复选择器、详情、实时进度、基于真实状态的取消确认、**应用与还原**。联机修复也可直接来自 **Online-Fix.me**，无需账号，也没有每日限额。每一项都会清楚标注为 **BetterOnlineFix**、**Online-Fix.me**、**LuaTools Fix** 或 **Ryuu's Manifest Fix**。在 **桌面端**，**修复** 和 **移除** 位于库中游戏页面的齿轮图标旁边。移除已安装的游戏时也会将其卸载。

### 4. Ryuu's Manifest 回退：每天 +50 次免费下载
可选的第二个提供方，用于 `.lua` 下载、清单和修复 - 在 lua.tools 每天 25 次之外 **每天再获得 50 次免费下载**（独立提供方，有自己的限制与条款；绝不绕过 lua.tools 配额）。

- **设置 > Ryuu's Manifest**（紧挨账户下方）：用 Discord 连接，复制 `generator.ryuu.lol/api` 显示的 `auth_key`，粘贴并选择 **lua.tools 优先 + Ryuu 回退**（默认）、**Ryuu 优先** 或 **从不使用**。
- 当 lua.tools 达到每日上限且本地没有副本时，BetterLuaTools 会下载 Ryuu 的完整清单 ZIP（有效的 manifest pins + `.manifest` 文件），通过正常流程安装。
- Ryuu 的修复使用相同的应用/还原流程（`ryuu:<文件>` 条目）。
- **首次启动时的一次性弹窗** 会说明如何配置。
- 大屏幕模式中的所有提示气泡都会跟随 **Steam 当前实际使用的语言**（30 种语言）。

---

## 下载与安装

| 文件 | 说明 |
| --- | --- |
| **`BetterLuaTools-win-Setup.exe`** | 单用户一键安装程序（与官方 LuaTools Setup 相同风格）：无向导，安装到 `%LOCALAPPDATA%\BetterLuaTools`，创建桌面 + 开始菜单快捷方式并启动应用 |
| **`BetterLuaTools-win-Portable.zip`** | 便携版：解压到任意位置并运行 `BetterLuaTools.exe` |
| `BetterLuaTools-<version>-full.nupkg`、`RELEASES`、`releases.win.json` | 应用自带更新器使用的 Velopack feed |

1. 从最新 Release 下载 **`BetterLuaTools-win-Setup.exe`** 并双击。
2. 首次启动时，应用会把打好补丁的 BetterSteamTools 应用到 Steam（原始文件会备份，卸载时恢复）。如果有游戏正在运行，补丁会等到下次启动。
3. 开始玩：在大屏幕模式打开游戏页面，使用 **添加 / 移除 / 修复** - **无需重启 Steam**。

**要求：** Windows 10/11 x64 和 Steam。Setup 会在缺少时自动安装 .NET 8 Desktop Runtime。应用本身不需要管理员权限（仅当 Steam 文件夹不可写时才需要 UAC）。

**卸载：** Windows *设置 > 应用 > BetterLuaTools*（卸载程序会恢复 Steam 原始文件）。

---

## 更新、兼容性与安全

- **更新来自本 GitHub 仓库**：应用读取 `brafLake/BetterLuaTools` 的 Releases feed（从 Steam 启动时自动检查，也可在设置中手动 *检查更新*）。每个 release 都包含打好补丁的应用 + payload，因此 **我们的修改始终优先保留**，新版本也会持续兼容更新后的 LuaTools。
- **本地回退**：`luavault`、`fixcache` 和 `fixstate` 会复用本机已有内容。Ryuu's Manifest 是可选的独立服务；其免费套餐按 Ryuu 自身条款每天允许 50 次下载（与本项目无关）。
- **Steam 文件有保护**：打好补丁的 `OpenSteamTool.dll`、`dwmapi.dll` 和 `opensteamtool.toml` 在安装前备份、卸载时恢复；官方 LuaTools 插件目录不会被修改（`bpm-mod` 优先）。

---

## 文档与语言

- [doc/INSTALL.md](doc/INSTALL.md) - 安装、便携版、卸载、Ryuu、故障排查（英文）
- [doc/ARCHITECTURE.md](doc/ARCHITECTURE.md) - 内部原理（英文）
- [doc/BUILD.md](doc/BUILD.md) - 构建、Velopack 发布、同步未来 LuaTools 版本（英文）
- [README.md](README.md) - English · [README.pt-BR.md](README.pt-BR.md) - Português · [README.es.md](README.es.md) - Español · [README.ru.md](README.ru.md) - Русский
- [CHANGELOG.md](CHANGELOG.md) · [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)

**许可：** LuaTools 基础与 BetterLuaTools 修改为 MIT。BetterSteamTools 补丁及编译的 DLL 为 GPL-3.0。Ryuu's Manifest 是无关的第三方服务。

> 会修改本地 Steam/LuaTools 行为。请仅用于您有权使用的游戏和许可证，遵守 Steam 条款和当地法律。不托管或分发任何游戏内容。