# BetterLuaTools

**[LuaTools](https://github.com/madoiscool/LuaTools) 的 fork（基于 v1.3.4）：把 LuaTools 带入 Steam 的 Big Picture（GamepadUI）——全程可用手柄操作——并且无需重启 Steam 即可添加/移除游戏、应用/还原游戏修复。**

**语言：** [English](README.md) · [Português (Brasil)](README.pt-BR.md) · [Español](README.es.md) · **简体中文** · [Русский](README.ru.md)

本仓库是 **LuaTools 的 fork**：`src/` 下的 C# 代码是 LuaTools 1.3.4，BetterLuaTools 的修改已应用在 `betterluatools` 分支；mod 相关文件（安装脚本、注入的前端脚本、BetterSteamTools 补丁、测试与文档）位于仓库根目录。 （GitHub 没有按仓库原生的 README 翻译功能：每种语言是单独的 README 文件，上面已互相链接；`doc/` 中的详细文档为英文。）

---

## 这是什么

[LuaTools](https://github.com/madoiscool/LuaTools) 是一个 Windows 客户端（WPF/.NET 8），用于管理 Steam `stplug-in` 里的 `.lua` 文件，并附带一个在商店页面注入“Adicionar via LuaTools”按钮的插件。[BetterSteamTools](https://github.com/madoiscool/BetterSteamTools)（OpenSteamTool 的 fork）是让 Steam 加载这些 lua 并应用 manifest 覆盖的 DLL。

**BetterLuaTools** 将两者整合在一起，并增加了：

1. **Big Picture（GamepadUI）内的 LuaTools 界面** —— 在每个库中游戏的页面、Jogar/Instalar/Comprar 按钮下方新增一行按钮，可用手柄导航：
   - **通过 LuaTools 添加** / **通过 LuaTools 移除**
   - **通过 LuaTools 修复**（LuaTools 修复：Denuvo、Online-Fix、Rockstar、通用等）
   - **重启 Steam**（回到 Big Picture 并重新打开该游戏页面）
2. **热添加 / 热移除** —— `bst/btl-hotadd.patch` 让 Steam 运行时新增或删除 `.lua` 立即反映到库和原生安装器，**Big Picture 与桌面模式**都生效，无需重启 Steam。
3. **在 Big Picture 中管理修复** —— 选择、应用（带进度弹窗和取消）、还原并查看已应用状态，与桌面版使用同一套流程（`DownloadQueue` + `ManifestJobFactory`）。
4. **打开游戏页面** —— 添加完成后游戏热进入库，mod 会在 Big Picture 中打开它的原生页面（`OpenSteamAppPage`）。
5. **本地离线回退** —— 当 lua.tools 拒绝下载（例如每天 25 次的额度）时，添加流程和修复的 `manifest` 槽位会复用本机已有内容（`luavault` 和 `fixcache`），不发起网络请求。
6. **健壮性与安全性** —— 本地后端校验 HTTP 方法并阻止 CSRF，CEF 桥并发化并带超时，队列串行化，修复了取消/修复串联问题，BetterSteamTools C++ 代码加锁，并完成了全面审计（见 [doc/AUDIT.md](doc/AUDIT.md)）。

官方 LuaTools 插件目录（`%APPDATA%\LuaToolsGui\plugin\`）**不会被修改**：打过补丁的 DLL 优先使用 `%APPDATA%\LuaToolsGui\bpm-mod\` 中的文件，因此重新安装/更新官方插件不会覆盖 mod 界面。

---

## 功能

### Big Picture 游戏页面
- 竖直按钮列，由原生按钮克隆而来并注册为 GamepadUI 导航树中的真实节点（`layout: 1`）：十字键上/下遍历，A 激活，B 取消对话框。
- 行只在后端确认游戏是否已添加后才出现（避免“添加 → 移除 → 移除+修复”闪烁）；行重建时手柄焦点保留在同一按钮上。
- 按钮与文本本地化为葡萄牙语（巴西）和英语。

### 修复（Correções）
- 打开时总是向后端重新读取列表（`GetGameFixes`，带超时；无效响应保留缓存并在约 3 秒后重试）。
- 单个修复直接进入详情；多个修复显示选择器。详情包含纯文本说明、将要应用的内容（`.lua` manifest 和/或解压到游戏目录的文件，带备份）以及应用/还原/取消按钮。
- **应用是串联的**：先安装 manifest（版本化 lua 写入 `stplug-in`，热重载）；只有成功后才将修复文件入队并解压（还原记录在 `.luatools-fix/<hash>.json`）。状态会覆盖这个过渡阶段。
- **进度弹窗**：默认按钮是 **隐藏**（A 只关闭弹窗，行上的按钮可重新打开）；**取消** 在右侧，使用危险样式。轮询从“正在开始修复…”就开始，带错误计数与超时。
- **取消会确认真实状态**：调用 `GetGameFixStatus`，若已完成则显示“已应用”，若已失败则显示真实错误，之后才显示“已取消”。每个流程都属于一个 appid。
- **还原** 与安装使用同一队列门串行执行，有活动任务时会被拒绝；结果提示只显示在发起还原的游戏页面。
- 仅 manifest 的修复会在 `%APPDATA%\LuaToolsGui\fixstate` 写入“已应用”标记（无还原）；带文件的修复要求游戏已安装；应用了 0 个文件的修复不会留下虚假记录/索引。

### 热添加 / 热移除
- **从页面按钮添加**：FastFetch 直接下载或打开来源选择器；完成后“已添加游戏！”对话框提供 **打开游戏页面**（默认选中）和 **稍后**。
- **移除** 删除 `stplug-in` 中的 `.lua`，BetterSteamTools 立即撤销许可；对话框不再要求重启。
- 检查来源时 **取消** 会中止进行中的检查；`/remove` 也会取消进行中的添加；安装期间取消会在文件之间中断。
- 添加轮询容忍无效 JSON（计为错误；12 次错误 = 失败）以及后端重启/状态丢失（`stateAvailable:false` → 几次轮询后失败，而不是卡在“正在检查可用性…”）。

### Big Picture 中的商店
- 商店页面上的 **通过 LuaTools 添加** 按钮及其弹窗，通过 `vgp_*` 事件用手柄控制（十字键移动、A 激活、B/X/Esc 关闭）。成功后自动创建并选中 **打开游戏页面** 按钮；若无法打开页面，弹窗会显示错误并保持打开。
- 覆盖层控制器会在可操作行出现/消失时重新同步选择，忽略不可点击的行，并清除旧的焦点标记（只保留一个高亮按钮）。桌面商店页面继续使用旧版扫描器/Gamepad API；在 BPM 中 `vgp` 控制器活动时旧扫描器会关闭。

### 桌面模式
- BetterSteamTools 补丁会即时刷新桌面客户端的库和主页（Big Picture 与桌面共享概览流）。
- 桌面 LuaTools 应用保留全部界面（Fixes/Downloads 使用同一流程与回退）。

### 离线回退
- **luavault**（`%APPDATA%\LuaToolsGui\luavault\<appid>`）：添加时使用已下载的 `default` 变体；修复的 `manifest` 槽位使用 `BuildId` 与文件名 **或** 修复标题匹配的 `build` 变体。
- **fixcache**（`%APPDATA%\LuaToolsGui\fixcache\<appid>\<修复键>\<slot>.<ext>`）：每次成功的修复下载都会复制到这里；若之后服务器失败（额度、网络或超时），直接使用缓存而不再请求。
- **Ryuu's Manifest（可选回退/备用服务）**：在 *设置 > Ryuu's Manifest* 中点击用 Discord 连接（`generator.ryuu.lol/login?next=/api` — 需要加入 Ryuu 的 Discord 服务器），把 `/api` 页面显示的 `auth_key` 粘贴到输入框，并选择提供方（**lua.tools 优先、Ryuu 作为回退**［默认］、**Ryuu 优先** 或 **从不使用**）。当 lua.tools 失败（例如每天 25 次额度）且 luavault 没有副本时，会从 Ryuu 下载 `.lua`（`GET /api/download/{appid}?file_type=lua`，`X-Auth-Key`；若未生成则通过 `/request?appid=` 请求生成一次后重试）。配置 `auth_key` 后，Ryuu 针对已安装游戏的 **修复（fixes）** 也会出现在 BPM 的修复列表中（`generator.ryuu.lol/files/fixes.json`；使用密钥从 `/fixes/<文件>.zip` 下载，缓存在 `fixcache`，并使用同一回退机制）。Ryuu 免费方案为每天 50 次下载，受其自身限制与条款约束——这是用户自行选择的另一提供方，并不绕过 lua.tools 的额度。
- 如果两者都没有，该下载仍依赖 lua.tools（见“限制”）。

---

## 工作原理（简述）

```
Steam (steam.exe)
  dwmapi.dll (proxy) -> OpenSteamTool.dll = BetterSteamTools + bst/btl-hotadd.patch
  license/package-0 hooks, SteamUI queue (QueueTouch/QueueRemoval/RunFrame),
  BuildDepotDependency (setManifestid + self-heal), AppLicensesChanged_t callback
        ^ .lua hot reload (FileWatchers)                    | CDP 127.0.0.1:8080
LuaTools.exe (WPF) + LuaTools.dll (this fork)
  - HTTP 127.0.0.1:6767 (/has /add /remove /fixes /open-app ...)
  - CefInjectorService: injects scripts into GamepadUI and store, drains bridge RPCs
    (atomic claim, off-loop execution, timeouts)
  - DownloadQueue + ManifestJobFactory: add/fix/revert, fallbacks, fixcache
        ^ RPC (window.Millennium.callServerMethod)           | injected scripts
Steam CEF (Big Picture / GamepadUI and store)
  - frontend/luatools-bpm.js -> game-page button row + modals
  - frontend/luatools.js     -> store button/popup + overlay controller
```

1. **注入**：`CefInjectorService` 约每秒轮询 `http://127.0.0.1:8080/json`，当 `__LuaToolsBpmReady` / `__LuaToolsReady` 缺失时把 `luatools-bpm.js` 注入 GamepadUI 窗口、把 `luatools.js` 注入 `store.steampowered.com` 页面（SPA 导航后会自动重注）。
2. **RPC 桥**：脚本调用 `window.Millennium.callServerMethod("luatools", 方法, 参数)`。polyfill 把调用存入 `_pending`（25 秒超时）；注入器原子地领取待处理请求，在循环之外调用对应本地 HTTP 路由，再在页面中调用 `__ltDeliver(id, 响应)` 交付（不依赖被 Big Picture 的 CEF 严格节流的定时器）。
3. **`.lua` 热重载**：在 `config/stplug-in` 新建/删除文件（或编辑 `opensteamtool.toml`）会触发 BetterSteamTools 的文件监视器重新解析 lua（`LuaConfig`）、更新 package 0（`NotifyLicenseChanged`）、在 `AppLicensesChanged_t` 回调中强制整库重载、在 SteamUI 中标记变化的游戏（`QueueTouch`）、隐藏被移除的游戏（`QueueRemoval` 清除 `OwnershipFlags`）并在重新添加时恢复标记（`CancelRemoval`）。
4. **修复**：`/fixes/{appid}` 查询 lua.tools API 并返回 `applied`、`canApply`、`canRevert`、`active`。应用时入队 manifest 并串联修复文件；还原使用备份记录。

完整细节（英文）：[doc/ARCHITECTURE.md](doc/ARCHITECTURE.md) 与 [doc/AUDIT.md](doc/AUDIT.md)。

---

## 安装

### 最终用户（.exe 安装包 — 与 LuaTools 官方安装器相同风格）

1. 下载最新 Release 中的 **`BetterLuaTools-win-Setup.exe`**，双击运行（接受 UAC 提示）。
2. 安装器是单文件自包含安装程序：将 BetterLuaTools 解压到 `Program Files\BetterLuaTools`，**内置未修改的官方前置组件**（LuaTools 1.3.4 便携 zip 与 BetterSteamTools v1.1.1 Release zip），并以管理员身份运行 `install.ps1 -Bootstrap` — 无需另行下载：
   - 如果缺少 **LuaTools 1.3.4**，先安装内置的官方版本；
   - 如果 Steam 目录缺少官方 **BetterSteamTools** DLL，先放入内置的官方版本（它们随后成为备份原件）；
   - 备份原件，安装打过补丁的 `LuaTools.dll` 与 `bpm-mod` 前端，向 Steam 写入打过补丁的 `OpenSteamTool.dll`/`dwmapi.dll` 和 `[update] enabled = false`，并以普通桌面用户身份重启 LuaTools 与 Steam（Big Picture）。
3. 要求：Windows 10/11 x64、Steam、管理员权限（UAC），Steam 中没有正在运行的游戏。如果 Steam 原已打开，会被关闭并以 Big Picture（`-gamepadui`）重启；关闭后若失败会自动重启。
4. **卸载**：Windows *设置 > 应用*（或开始菜单中的 *卸载 BetterLuaTools* 快捷方式）。卸载程序先运行 `uninstall.ps1`（恢复原始 `LuaTools.dll`、Steam DLL 与 `opensteamtool.toml`，删除从零生成的 TOML，按原启动模式重启 LuaTools/Steam），再删除 `Program Files\BetterLuaTools`。

仓库根目录也保留了同样的脚本供高级用户使用（管理员 PowerShell）：

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Bootstrap
# 参数：-SkipSteamTools（仅 LuaTools）| -SteamDir "D:\Steam" | -Force
powershell -ExecutionPolicy Bypass -File .\uninstall.ps1
```

完整指南（英文）：[doc/INSTALL.md](doc/INSTALL.md)。


### 从源码构建

```powershell
# 1) LuaTools（本 fork）：把打补丁的 DLL 编译到 build\
dotnet build src\LuaToolsGui\LuaToolsGui.csproj -c Release -o build

# 2) 打补丁的 BetterSteamTools：克隆上游、应用 bst\btl-hotadd.patch 并编译
powershell -ExecutionPolicy Bypass -File .\bst\build-bst-release.ps1

# 3) 安装（需要 build\LuaTools.dll 和 build\bst\*.dll）
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

要求与细节（英文）：[doc/BUILD.md](doc/BUILD.md)。

---

## Big Picture 操作

| 场景 | 操作 | 控制 |
| --- | --- | --- |
| 游戏页面 | 从主按钮向下进入 LuaTools 行 | 十字键下 / 摇杆 |
| LuaTools 行（竖列） | 浏览 添加/移除、修复、重启 | 十字键上/下 |
| LuaTools 行 / 弹窗 | 激活 | A |
| 弹窗（并排按钮） | 切换按钮 | 十字键左/右 |
| 修复进度弹窗 | 默认“隐藏”（A 只隐藏；行上的按钮重新打开）；“取消”在右侧 | 十字键右 + A |
| 商店添加弹窗（成功） | 已默认选中“打开游戏页面”；“关闭”在左侧 | A / 十字键左 |
| 弹窗 | 取消 / 返回（进度弹窗中为隐藏） | B 或 Esc |
| 来源选择器（FastFetch 关闭） | 选择来源（来源出现后焦点离开“取消”） | 十字键 + A |
| 商店覆盖层 | 移动 / 激活 / 关闭 | 十字键 / A / B 或 X |

---

## 安全

- HTTP 后端只监听 `127.0.0.1:6767`，并且 **校验每条路由的 HTTP 方法**（读取/状态用 GET，动作用 POST），**拒绝跨站请求**（外部站点的 `Sec-Fetch-Site`/`Origin` → 403）。已移除 `Access-Control-Allow-Origin: *`。任意网页再也无法通过 `<img>`/`fetch` 触发 `/remove/{appid}`、`/add/{appid}`、`/fixes/.../apply` 等。
- 没有会话令牌；本地工具（CEF 桥、curl/PowerShell）照常工作。
- BetterSteamTools 构建将自动更新器 **编译排除**（`-DOST_ENABLE_UPDATER=OFF`），版本为 `v1.1.1-btl`；`install.ps1` 还会写入 `[update] enabled = false`。
- `PicsDiag` 诊断（硬编码应用转储与令牌日志）即使在 `-Logging` 构建中也被排除，令牌永不写入日志。

---

## 限制

- **lua.tools 额度**：每天 25 次下载由 lua.tools 服务器强制执行（按账号；适用于 lua 和 `/api/denuvo/download` 的修复 zip）。BetterLuaTools **不会绕过**；回退只复用本机已有文件。从未下载过的修复 zip 只能等每日重置或订阅 lua.tools Supporter。
- **BPM 游戏页面** 依赖 GamepadUI 内部结构（`m_Tree`、`Ctor(tree, parent, ring)`、`layout` 0/1）；脚本通过结构特征（`autoFocus` 节点 + `overview.appid`）并辅以多语言词表查找主按钮。Valve 大改可能需要在 `frontend/luatools-bpm.js` 中调整。
- **`Invalid content configuration` / 0 usable depots**：热添加后 PICS 实时缓存缺少/正在更换 appinfo 所致。`BuildDepotDependency` 守卫会令调用失败，self-heal 每 2 秒重新评估该应用、最长约 90 秒；appinfo 到达后原生下载继续。若仍不行，使用 **重启 Steam**。
- **BetterSteamTools 依赖 `steam-monitor` 的匹配模式**（自动下载到 `<Steam>\opensteamtool\pattern|ipc`）。若 Steam 更新后某个 hook 不再存在，会跳过而不崩溃，但热添加可能暂停，直到上游发布新模式。
- **`dwmapi.dll` 必须与 `OpenSteamTool.dll` 成对**（内置 `ProxyHeal` 会在下次启动时重写不一致的文件）。切勿在 Steam 根目录使用 Debug 版 `dwmapi.dll`。
- **自动更新**：打过补丁的 DLL 关闭了 LuaTools 应用的静默自动更新；官方插件可自由更新（mod 使用 `bpm-mod\`）。手动更新 LuaTools 应用后需重新运行 `install.ps1 -Force`；官方 BetterSteamTools 更新覆盖后需重新运行 `install.ps1`。
- **BPM 商店 CEF 的定时器节流**（`visibilityState = "hidden"`）：因此 polyfill 通过 `__ltDeliver` 交付，弹窗初始焦点为同步，商店弹窗同步选中“打开游戏页面”。
- **手柄**：虚拟手柄（ViGEm/XInput）在 BPM CEF 内不可见于 `navigator.getGamepads()`；事件以 `vgp_*` 到达，原生导航使用 GamepadUI 焦点树。桌面商店页面保留旧版扫描器/Gamepad API。
- **仅 manifest 的修复** 没有还原（没有可恢复的 lua/manifest 备份）。
- **仅限 Windows 版 Steam**；测试于 2026 年 12 月的 Steam（build 1797911173）。

---

## 仓库结构

```
src/                      LuaTools 1.3.4 C# 代码 + BetterLuaTools 修改（betterluatools 分支）
tests/                    LuaTools .NET 测试（含 BigPictureNavigationTests）
install.ps1               安装器（LuaTools + BetterSteamTools，完整预检，备份，-Bootstrap）
uninstall.ps1             卸载器（恢复备份、删除生成的 TOML、保留 BPM 启动模式）
installer/
  BetterLuaTools.iss      script do Inno Setup 6 que gera o BetterLuaTools-win-Setup.exe
frontend/
  luatools-bpm.js         注入 GamepadUI（按钮行、弹窗、修复、添加流程）
  luatools.js             注入商店（按钮/弹窗 + 覆盖层控制器）
bst/
  btl-hotadd.patch        BetterSteamTools 补丁（热添加/热移除、锁、self-heal、关闭更新器）
  build-bst-release.ps1   编译打补丁的 BetterSteamTools（克隆上游、应用补丁、CMake+Ninja）
scripts/
  Test-InstallScripts.ps1 install.ps1/uninstall.ps1 的隔离（模拟）测试
  New-Installer.ps1      gera o instalador .exe (ISCC + prerequisitos oficiais embutidos)
doc/                      文档（架构、安装、构建、审计；英文）
THIRD-PARTY-NOTICES.md    第三方许可与致谢（再分发前请阅读）
CHANGELOG.md              版本历史
LICENSE                   LuaTools 的 MIT 许可（沿用上游）
```

本地生成、**不纳入版本控制**：`build/`、`backup/`、`dist/`、`bin/`、`obj/`。

---

## 文档（英文）

- [doc/ARCHITECTURE.md](doc/ARCHITECTURE.md) — 内部原理：组件、HTTP 路由、CEF 桥、下载队列、修复、BetterSteamTools 补丁、前端、安全。
- [doc/INSTALL.md](doc/INSTALL.md) — 安装、卸载、备份、参数、自动更新、故障排除。
- [doc/BUILD.md](doc/BUILD.md) — 要求、编译 C# 与 C++、测试、发布打包。
- [doc/AUDIT.md](doc/AUDIT.md) — 审计发现（前端、后端、BST、脚本）与修复。
- [doc/LuaTools-README.original.md](doc/LuaTools-README.original.md) — LuaTools 上游原始 README。

---

## 许可与致谢

- LuaTools 基础代码为 **MIT**（`LICENSE`，Copyright (c) 2026 LuaTools），本 fork 继续沿用 MIT。
- BetterLuaTools 自身的修改（安装脚本、`frontend/luatools-bpm.js`、`frontend/luatools.js` 的改动、文档及 `src/` 修复）以 **MIT** 发布。
- `bst/btl-hotadd.patch` 是 **BetterSteamTools / OpenSteamTool**（**GPL-3.0**）的衍生补丁：补丁及生成的 DLL（`OpenSteamTool.dll`/`dwmapi.dll`）遵循 GPL-3.0。参见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) 和 [licenses/GPL-3.0.txt](licenses/GPL-3.0.txt)。
- `frontend/luatools.js` 源自公开插件 [madoiscool/ltsteamplugin](https://github.com/madoiscool/ltsteamplugin)（发布时上游未发现许可文件）；已注明作者，仅为互操作性保留——见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

致谢：[madoiscool/LuaTools](https://github.com/madoiscool/LuaTools)、[madoiscool/BetterSteamTools](https://github.com/madoiscool/BetterSteamTools)、[OpenSteam001/OpenSteamTool](https://github.com/OpenSteam001/OpenSteamTool)、[madoiscool/ltsteamplugin](https://github.com/madoiscool/ltsteamplugin)、[madoiscool/steam-monitor](https://github.com/madoiscool/steam-monitor)、[IlluminaeX/luatools-tools](https://github.com/IlluminaeX/luatools-tools)、[swwayps/luatools-moon](https://github.com/swwayps/luatools-moon)。

---

**声明**：本项目会修改 Steam 客户端与 LuaTools 的本地行为。请仅用于你有权使用的游戏/许可，遵守 Steam 服务条款及当地法律。本项目不托管或分发游戏内容，也不绕过第三方服务器限制。