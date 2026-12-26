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
- **Ryuu's Manifest（可选回退/替代提供方；也提供 fixes）**：在 *设置 > Ryuu's Manifest* 中点击 **用 Discord 连接并复制 auth_key**（`generator.ryuu.lol/login?next=/api` - 需要加入 Ryuu 的 Discord 服务器），复制 `/api` 显示的 `auth_key` 并粘贴；选择提供方模式（**lua.tools 优先，Ryuu 作为回退** [默认]、**Ryuu 优先** 或 **从不使用 Ryuu**）。当 lua.tools 失败且 luavault 没有副本时，BetterLuaTools 下载 Ryuu 的 manifest 包（`GET /api/download/{appid}?file_type=manifest`，带 `X-Auth-Key`；404 时通过 `/request?appid=` 请求生成一次并重试一次），这是一个包含 `<appid>.lua`（有效的 `setManifestid` 行）和 depot `.manifest` 文件的 ZIP，通过正常的 `InstallZip` 流程安装并保存到 luavault。添加源选择器会把 **Ryuu** 显示为可用（*Ryuu 优先* 模式下排在其他源之前），当回退实际提供下载时添加状态显示 `via Ryuu's Manifest`。配置 `auth_key` 后，已安装游戏的 **Ryuu fixes** 也会出现在 BPM fixes 列表中（`generator.ryuu.lol/files/fixes.json`，公开；id 为 `ryuu:<文件名>`）：用密钥从 `/fixes/<文件名>` 下载，缓存到 `fixcache`，通过相同的 `ApplyDenuvoFix`/`RevertDenuvoFix` 流程应用/还原。Ryuu 免费额度为每天 50 次下载，受 Ryuu 自身限制和条款约束 - 它是用户自行选择的独立提供方，**不会**绕过 lua.tools 每天 25 次的配额。 首次启动时会弹出一次性引导说明如何连接；BPM 修复选择器会把每项标为 **LuaTools Fix** 或 **Ryuu's Manifest Fix**；所有模组提示气泡都会跟随 Steam 当前界面语言。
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

### 最终用户（Setup.exe + Portable.zip - 与官方 LuaTools v1.3.4 发布相同风格）

1. 从最新 Release 下载 **`BetterLuaTools-win-Setup.exe`** 并双击。与官方 `LuaTools-win-Setup.exe`（Velopack 1.2.0）一样，它是单用户一键安装程序：没有向导，安装到 `%LOCALAPPDATA%\BetterLuaTools`，在桌面和开始菜单创建快捷方式（`BetterLuaTools`），在 Windows *设置 > 应用* 中注册并启动应用。
2. 首次启动时，应用把前端复制到 `%APPDATA%\LuaToolsGui\bpm-mod`；如果 Steam 还没有打好补丁的 `OpenSteamTool.dll`/`dwmapi.dll`（或 `opensteamtool.toml` 缺少 `[update] enabled = false`），会以管理员权限运行一次 `patch-steam.ps1`（UAC）- 把原文件备份到 `%APPDATA%\LuaToolsGui\betterluatools-backup\steam-bst-original`，如果 Steam 正在运行则关闭并以相同模式重启，如果有游戏正在运行则延后。它还会停止从其他文件夹运行的另一份 LuaTools。日志：`%APPDATA%\LuaToolsGui\betterluatools.log`。
3. **便携选项**：下载 **`BetterLuaTools-win-Portable.zip`**，解压到任意文件夹并运行 **`BetterLuaTools.exe`** - 无需安装、快捷方式或注册表项；首次启动执行同样的引导（设置仍保存在 `%APPDATA%\LuaToolsGui`）。
4. 要求：Windows 10/11 x64、Steam、.NET 8 Desktop Runtime x64（Setup 会在缺失时自动引导安装；便携 zip 需要已安装运行时），应用 Steam 补丁/恢复期间 Steam 上不能有游戏运行。
5. **卸载**：Windows *设置 > 应用 > BetterLuaTools*。Velopack 卸载钩子会删除 `bpm-mod` 并启动提权的恢复助手（UAC），它恢复 Steam 原始文件、在 Steam 原先运行时以相同模式重启并删除备份；随后 Velopack 删除 `%LOCALAPPDATA%\BetterLuaTools`、快捷方式和应用条目。`%APPDATA%\LuaToolsGui` 中的用户数据（设置、luavault、fixcache）会保留。

Release 资产与官方 LuaTools v1.3.4 发布一致：`BetterLuaTools-win-Setup.exe`、`BetterLuaTools-win-Portable.zip`、`BetterLuaTools-<version>-full.nupkg`、`RELEASES`、`releases.win.json`。

完整指南（首次启动引导、便携版、卸载、备份、Ryuu、故障排查）：[doc/INSTALL.md](doc/INSTALL.md)（英文）。

### 从源码构建

```powershell
# 1) LuaTools（本 fork）：编译应用到 build\
dotnet build src\LuaToolsGui\LuaToolsGui.csproj -c Release -o build

# 2) 打好补丁的 BetterSteamTools：克隆上游、应用 bst\btl-hotadd.patch 并编译
powershell -ExecutionPolicy Bypass -File .\bst\build-bst-release.ps1

# 3) Velopack 发布（dist\ 中生成 Setup.exe + Portable.zip + feed 资产；需要 vpk 1.2.0）
powershell -ExecutionPolicy Bypass -File .\scripts\New-VelopackRelease.ps1 -Version 1.0.1
```

要求与细节：[doc/BUILD.md](doc/BUILD.md)（英文）。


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
- BetterSteamTools 构建把自更新器编译在外（`-DOST_ENABLE_UPDATER=OFF`），内嵌版本为 `v1.1.1-btl`；`patch-steam.ps1` 还会在 `opensteamtool.toml` 中写入 `[update] enabled = false`。
- `PicsDiag` 诊断（硬编码应用转储与令牌日志）即使在 `-Logging` 构建中也被排除，令牌永不写入日志。

---

## 限制

- **lua.tools 额度**：每天 25 次下载由 lua.tools 服务器强制执行（按账号；适用于 lua 和 `/api/denuvo/download` 的修复 zip）。BetterLuaTools **不会绕过**；回退只复用本机已有文件。从未下载过的修复 zip 只能等每日重置或订阅 lua.tools Supporter。
- **BPM 游戏页面** 依赖 GamepadUI 内部结构（`m_Tree`、`Ctor(tree, parent, ring)`、`layout` 0/1）；脚本通过结构特征（`autoFocus` 节点 + `overview.appid`）并辅以多语言词表查找主按钮。Valve 大改可能需要在 `frontend/luatools-bpm.js` 中调整。
- **`Invalid content configuration` / 0 usable depots**：热添加后 PICS 实时缓存缺少/正在更换 appinfo 所致。`BuildDepotDependency` 守卫会令调用失败，self-heal 每 2 秒重新评估该应用、最长约 90 秒；appinfo 到达后原生下载继续。若仍不行，使用 **重启 Steam**。
- **BetterSteamTools 依赖 `steam-monitor` 的匹配模式**（自动下载到 `<Steam>\opensteamtool\pattern|ipc`）。若 Steam 更新后某个 hook 不再存在，会跳过而不崩溃，但热添加可能暂停，直到上游发布新模式。
- **`dwmapi.dll` 必须与 `OpenSteamTool.dll` 成对**（内置 `ProxyHeal` 会在下次启动时重写不一致的文件）。切勿在 Steam 根目录使用 Debug 版 `dwmapi.dll`。
- **更新与未来 LuaTools 兼容性**：应用通过本 fork 的 Velopack 发布自动更新（从 Steam 打开时自动，也可在设置中手动检查），未来 BetterLuaTools 版本会带来对上游 LuaTools 的兼容，同时我们的修改始终优先保留。BetterSteamTools 更新器已编译移除、TOML 更新已禁用、从不提供官方 BetterSteamTools“更新”，官方插件更新也无法覆盖 bpm-mod。如果官方 LuaTools/BST/Steam 更新仍然替换了我们的文件，下一次启动 BetterLuaTools 会发现并自动重新应用补丁（UAC）。
- **BPM 商店 CEF 的定时器节流**（`visibilityState = "hidden"`）：因此 polyfill 通过 `__ltDeliver` 交付，弹窗初始焦点为同步，商店弹窗同步选中“打开游戏页面”。
- **手柄**：虚拟手柄（ViGEm/XInput）在 BPM CEF 内不可见于 `navigator.getGamepads()`；事件以 `vgp_*` 到达，原生导航使用 GamepadUI 焦点树。桌面商店页面保留旧版扫描器/Gamepad API。
- **仅 manifest 的修复** 没有还原（没有可恢复的 lua/manifest 备份）。
- **仅限 Windows 版 Steam**；测试于 2026 年 12 月的 Steam（build 1797911173）。

---

## 仓库结构

```
src/                      LuaTools 1.3.4 C# 代码 + BetterLuaTools 修改（branch betterluatools）
tests/                    LuaTools .NET 测试（包含 BigPictureNavigationTests）
packaging/
  patch-steam.ps1         提权助手：备份原始文件、安装补丁后的 BST DLL、禁用 TOML 更新器
  restore-steam.ps1       提权助手：卸载时恢复/移除 Steam 文件（保持启动模式）
frontend/
  luatools-bpm.js         注入 GamepadUI（按钮行、模态框、fixes、添加流程）
  luatools.js             注入商店（按钮/弹窗 + 覆盖层控制）
bst/
  btl-hotadd.patch        BetterSteamTools 补丁（hot-add/hot-remove、锁、自愈、关闭更新器）
  build-bst-release.ps1   编译补丁后的 BetterSteamTools（克隆上游、应用补丁、CMake+Ninja）
scripts/
  New-VelopackRelease.ps1 生成官方风格 release：setup、portable zip、nupkg、RELEASES、releases.win.json
  Sync-Upstream.ps1     rebases this fork onto a newer upstream LuaTools tag (maintainer helper)
doc/                      文档（架构、安装、构建、审计）
THIRD-PARTY-NOTICES.md    第三方许可与致谢（再分发前请阅读）
CHANGELOG.md              版本历史
LICENSE                   LuaTools MIT 许可（保留自上游）
```

本地生成且**不提交**：`build/`（编译的 DLL）、`publish/`、`packaging/stage/`、`dist/`（release）、`bin/`/`obj/`。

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