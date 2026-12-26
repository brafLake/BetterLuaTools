# BetterLuaTools

**Форк [LuaTools](https://github.com/madoiscool/LuaTools) (на базе v1.3.4), который переносит LuaTools в Big Picture (GamepadUI) Steam — с полным управлением геймпадом — и добавляет/удаляет игры, применяет и откатывает исправления игр без перезапуска Steam.**

**Язык:** [English](README.md) · [Português (Brasil)](README.pt-BR.md) · [Español](README.es.md) · [简体中文](README.zh-CN.md) · **Русский**

Этот репозиторий **является форком LuaTools**: C#-код в `src/` — это LuaTools 1.3.4 с изменениями BetterLuaTools, уже применёнными в ветке `betterluatools`, а файлы мода (установщики, внедряемые фронтенды, патч BetterSteamTools, тесты и документация) лежат в корне репозитория. (В GitHub нет встроенной локализации README по репозиториям: каждый язык — отдельный файл README, ссылки выше; подробная документация в `doc/` — на английском.)

---

## Что это

[LuaTools](https://github.com/madoiscool/LuaTools) — Windows-клиент (WPF/.NET 8) для управления `.lua`-файлами в `stplug-in` Steam с плагином, который добавляет кнопку «Adicionar via LuaTools» на страницы магазина. [BetterSteamTools](https://github.com/madoiscool/BetterSteamTools) (форк OpenSteamTool) — DLL, благодаря которой Steam загружает эти lua и применяет переопределения манифестов.

**BetterLuaTools** объединяет оба проекта и добавляет:

1. **Интерфейс LuaTools внутри Big Picture (GamepadUI)** — строка кнопок на странице каждой игры в библиотеке, прямо под Jogar/Instalar/Comprar, с навигацией геймпадом:
   - **Добавить через LuaTools** / **Удалить через LuaTools**
   - **Исправить через LuaTools** (исправления LuaTools: Denuvo, Online-Fix, Rockstar, универсальные…)
   - **Перезапустить Steam** (возвращается в Big Picture и снова открывает страницу игры)
2. **Горячее добавление/удаление** — патч `bst/btl-hotadd.patch` заставляет добавленный или удалённый `.lua` при запущенном Steam **мгновенно** появляться/исчезать в библиотеке и штатном установщике — как в Big Picture, **так и** в режиме рабочего стола, без перезапуска Steam.
3. **Исправления из Big Picture** — выбор, применение (с окном прогресса и отменой), откат и просмотр состояния, через тот же конвейер, что и в настольном приложении (`DownloadQueue` + `ManifestJobFactory`).
4. **Открыть страницу игры** — после добавления игра горячо попадает в библиотеку, и мод открывает её штатную страницу в Big Picture (`OpenSteamAppPage`).
5. **Локальные офлайн-фолбэки** — когда lua.tools отказывает в загрузке (например, лимит 25/день), добавление и слот `manifest` исправления используют уже имеющееся на этом компьютере (`luavault` и `fixcache`), без сетевых запросов.
6. **Надёжность и безопасность** — локальный бэкенд проверяет HTTP-метод каждого маршрута и блокирует CSRF, CEF-мост работает конкурентно с таймаутами, очереди сериализованы, в C++ BetterSteamTools добавлены блокировки, исправлены отмена и цепочка исправлений, проведён полный аудит (см. [doc/AUDIT.md](doc/AUDIT.md)).

Официальная папка плагина LuaTools (`%APPDATA%\LuaToolsGui\plugin\`) **никогда не изменяется**: пропатченная DLL предпочитает файлы из `%APPDATA%\LuaToolsGui\bpm-mod\`, поэтому переустановка/обновление плагина не ломают интерфейс мода.

---

## Возможности

### Страница игры в Big Picture
- Вертикальный ряд кнопок, собранный из клонов штатных кнопок и зарегистрированный как реальные узлы в дереве навигации GamepadUI (`layout: 1`): D-pad вверх/вниз перемещает по столбцу, A активирует, B отменяет диалоги.
- Ряд появляется только после подтверждения бэкендом, добавлена ли игра (никакого мерцания «Добавить → Удалить → Удалить+Исправить»), и при пересоздании сохраняет фокус геймпада на той же кнопке.
- Надписи локализованы на португальский (Бразилия) и английский.

### Исправления
- Список всегда заново запрашивается у бэкенда при открытии (`GetGameFixes` с таймаутом; недействительные ответы сохраняют кэш и повторяются через ~3 с).
- Одно исправление — сразу подробности; несколько — выбор. Подробности показывают описание простым текстом, что будет применено (`.lua`-манифест и/или файлы, распакованные в папку игры с резервными копиями) и кнопки Применить/Откатить/Отмена.
- **Применение последовательное**: сначала манифест (версионный lua в `stplug-in`, горячая перезагрузка); только после его успеха файлы исправления ставятся в очередь и распаковываются (запись отката в `.luatools-fix/<hash>.json`). Статус отражает переход.
- **Окно прогресса**: кнопка по умолчанию — **Скрыть** (A только закрывает окно; кнопка в строке открывает его снова); **Отмена** справа, в опасном стиле. Опрос начинается сразу с «Запуск исправления…», есть счётчик ошибок и таймауты.
- **Отмена подтверждает реальное состояние** через `GetGameFixStatus`: если уже готово — «применено», если уже ошибка — показывается реальная ошибка, и только потом «отменено». Каждый поток привязан к одному appid.
- **Откат** сериализован с установками (тот же шлюз очереди) и отклоняется при активной задаче; уведомления показываются только на игре, начавшей откат.
- Исправления только с манифестом получают маркер «применено» в `%APPDATA%\LuaToolsGui\fixstate` (без отката); исправления с файлами требуют установленной игры; исправление, применившее 0 файлов, не оставляет ложной записи/индекса.

### Горячее добавление / удаление
- **Добавление кнопкой на странице**: FastFetch скачивает сразу или открывается выбор источника; по завершении диалог «Игра добавлена!» предлагает **Открыть страницу игры** (уже выбрана для геймпада) и **Позже**.
- **Удаление** стирает `.lua` из `stplug-in`, и BetterSteamTools мгновенно снимает лицензию; диалог больше не требует перезапуска.
- **Отмена** во время проверки источников прерывает текущую проверку; `/remove` также отменяет активное добавление; отмена во время установки останавливает процесс между файлами.
- Опрос добавления терпим к невалидному JSON (считается ошибкой; 12 ошибок = сбой) и к перезапущенному бэкенду/потере состояния (`stateAvailable:false` → сбой через несколько опросов вместо вечного «Проверка доступности…»).

### Магазин внутри Big Picture
- Кнопка **Adicionar via LuaTools** на страницах магазина со своим окном, управляемым событиями `vgp_*` (D-pad двигает, A активирует, B/X/Esc закрывает). При успехе кнопка **Открыть страницу игры** создаётся и выбирается автоматически; если страницу открыть не удалось, окно показывает ошибку и не закрывается.
- Контроллер оверлеев пересинхронизирует выбор при появлении/исчезновении активных строк, пропускает некликабельные строки и снимает старые метки фокуса (подсвечена одна кнопка). В настольном магазине остаётся старый сканер/Gamepad API; в BPM он отключается, пока активен контроллер `vgp`.

### Режим рабочего стола
- Патч BetterSteamTools мгновенно обновляет библиотеку и главную страницу настольного клиента (Big Picture и рабочий стол используют один поток обзоров).
- Настольное приложение LuaTools сохраняет все экраны (Fixes/Downloads используют тот же конвейер и фолбэки).

### Офлайн-фолбэки
- **luavault** (`%APPDATA%\LuaToolsGui\luavault\<appid>`): при добавлении используется уже скачанный вариант `default`; в слоте `manifest` исправления — вариант `build`, у которого `BuildId` совпадает с именем файла **или** с заголовком исправления.
- **fixcache** (`%APPDATA%\LuaToolsGui\fixcache\<appid>\<ключ-исправления>\<slot>.<ext>`): каждая успешная загрузка исправления копируется туда; если сервер позже недоступен (лимит, сеть или таймаут), используется кэш без нового запроса.
- **Ryuu's Manifest (необязательный резерв/альтернативный провайдер)**: в *Параметры > Ryuu's Manifest* нажмите подключение через Discord (`generator.ryuu.lol/login?next=/api` — нужно состоять в Discord-сервере Ryuu), скопируйте `auth_key` со страницы `/api` и вставьте в поле; выберите провайдер (**сначала lua.tools, Ryuu как резерв** [по умолчанию], **сначала Ryuu** или **никогда не использовать**). Если lua.tools недоступен (например, лимит 25/день) и в luavault нет копии, `.lua` скачивается у Ryuu (`GET /api/download/{appid}?file_type=lua`, `X-Auth-Key`; если файла нет — один запрос на генерацию через `/request?appid=` и повтор). При настроенном `auth_key` **исправления Ryuu** для установленных игр также появляются в списке исправлений BPM (`generator.ryuu.lol/files/fixes.json`; загрузка с `/fixes/<файл>.zip` по ключу, кэш в `fixcache` и откат тем же механизмом). Бесплатный тариф Ryuu даёт 50 загрузок в день и подчиняется его правилам — это отдельный провайдер, выбранный пользователем, а не обход лимита lua.tools.
- Если нет ни того, ни другого, загрузка зависит от lua.tools (см. «Ограничения»).

---

## Как это работает (кратко)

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

1. **Внедрение**: примерно раз в секунду `CefInjectorService` опрашивает `http://127.0.0.1:8080/json`, внедряет `luatools-bpm.js` в окно GamepadUI и `luatools.js` на страницы `store.steampowered.com`, если отсутствует `__LuaToolsBpmReady` / `__LuaToolsReady` (переживает SPA-навигацию).
2. **RPC-мост**: скрипты вызывают `window.Millennium.callServerMethod("luatools", метод, аргументы)`. Полифилл кладёт вызов в `_pending` с таймаутом 25 с; инжектор атомарно забирает ожидающие запросы, выполняет метод через локальный HTTP-маршрут и доставляет ответ вызовом `__ltDeliver(id, ответ)` на странице (без таймеров, которые жёстко троттлятся CEF Big Picture).
3. **Горячая перезагрузка `.lua`**: создание/удаление файла в `config/stplug-in` (или правка `opensteamtool.toml`) заставляет файловые наблюдатели BetterSteamTools переразобрать lua (`LuaConfig`), обновить package 0 (`NotifyLicenseChanged`), форсировать полную перезагрузку библиотеки в колбэке `AppLicensesChanged_t`, пометить изменённые приложения в SteamUI (`QueueTouch`), скрыть удалённые (`QueueRemoval` очищает `OwnershipFlags`) и восстановить флаги при повторном добавлении (`CancelRemoval`).
4. **Исправления**: `/fixes/{appid}` запрашивает API lua.tools и возвращает `applied`, `canApply`, `canRevert`, `active`. Применение ставит в очередь манифест и затем файлы исправления; откат использует запись резервных копий.

Подробности (на английском): [doc/ARCHITECTURE.md](doc/ARCHITECTURE.md) и [doc/AUDIT.md](doc/AUDIT.md).

---

## Установка

### Обычные пользователи (установщик .exe — в стиле официального установщика LuaTools)

1. Скачайте **`BetterLuaTools-win-Setup.exe`** из последнего Release и запустите двойным кликом (подтвердите UAC).
2. Установщик — единый самодостаточный файл: распаковывает BetterLuaTools в `Program Files\BetterLuaTools`, **включает немодифицированные официальные компоненты** (portable zip LuaTools 1.3.4 и Release zip BetterSteamTools v1.1.1) и запускает `install.ps1 -Bootstrap` с правами администратора — ничего отдельно скачивать не нужно:
   - если **LuaTools 1.3.4** отсутствует, сначала устанавливается встроенная официальная сборка;
   - если в папке Steam отсутствуют официальные DLL **BetterSteamTools**, сначала кладутся встроенные официальные файлы (они становятся резервными копиями);
   - оригиналы сохраняются в backup, устанавливаются пропатченная `LuaTools.dll` и фронтенды `bpm-mod`, Steam получает пропатченные `OpenSteamTool.dll`/`dwmapi.dll` и `[update] enabled = false`, а LuaTools и Steam (Big Picture) перезапускаются от имени обычного пользователя рабочего стола.
3. Требования: Windows 10/11 x64, Steam, права администратора (UAC), в Steam не запущена игра. Если Steam был открыт, он закрывается и перезапускается в Big Picture (`-gamepadui`); при сбое после закрытия Steam перезапускается автоматически.
4. **Удаление**: *Параметры > Приложения* Windows (или ярлык *Удалить BetterLuaTools* в меню «Пуск»). Деинсталлятор сначала запускает `uninstall.ps1` (восстанавливает оригинальные `LuaTools.dll`, DLL Steam и `opensteamtool.toml`, удаляет созданный с нуля TOML, перезапускает LuaTools/Steam в исходном режиме), затем удаляет `Program Files\BetterLuaTools`.

Те же скрипты лежат в корне репозитория для опытных пользователей (PowerShell от администратора):

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Bootstrap
# параметры: -SkipSteamTools (только LuaTools) | -SteamDir "D:\Steam" | -Force
powershell -ExecutionPolicy Bypass -File .\uninstall.ps1
```

Полное руководство (на английском): [doc/INSTALL.md](doc/INSTALL.md).


### Сборка из исходников

```powershell
# 1) LuaTools (этот форк): компилирует пропатченную DLL в build\
dotnet build src\LuaToolsGui\LuaToolsGui.csproj -c Release -o build

# 2) Пропатченный BetterSteamTools: клонирует upstream, применяет bst\btl-hotadd.patch и собирает
powershell -ExecutionPolicy Bypass -File .\bst\build-bst-release.ps1

# 3) установка (нужны build\LuaTools.dll и build\bst\*.dll)
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

Требования и детали (на английском): [doc/BUILD.md](doc/BUILD.md).

---

## Управление в Big Picture

| Контекст | Действие | Управление |
| --- | --- | --- |
| Страница игры | Вниз от главной кнопки к строке LuaTools | D-pad вниз / стик |
| Строка LuaTools (столбец) | Перебор Добавить/Удалить, Исправить, Перезапуск | D-pad вверх/вниз |
| Строка LuaTools / окна | Активировать | A |
| Окна (кнопки рядом) | Переключение кнопки | D-pad влево/вправо |
| Окно прогресса исправления | «Скрыть» по умолчанию (A только скрывает; кнопка в строке открывает снова); «Отмена» справа | D-pad вправо + A |
| Окно добавления в магазине (успех) | «Открыть страницу игры» уже выбрана; «Закрыть» слева | A / D-pad влево |
| Окна | Отмена / назад (в прогрессе — скрыть окно) | B или Esc |
| Выбор источника (FastFetch выкл.) | Выбрать источник (фокус уходит с «Отмена» при появлении источников) | D-pad + A |
| Оверлеи магазина | Двигать / активировать / закрыть | D-pad / A / B или X |

---

## Безопасность

- HTTP-бэкенд слушает только `127.0.0.1:6767`, **проверяет HTTP-метод каждого маршрута** (GET для чтения/статуса, POST для действий) и **отклоняет межсайтовые вызовы** (`Sec-Fetch-Site`/`Origin` с внешних сайтов → 403). Заголовок `Access-Control-Allow-Origin: *` удалён. Случайная веб-страница больше не может вызвать `/remove/{appid}`, `/add/{appid}`, `/fixes/.../apply` и т. п. через `<img>`/`fetch`.
- Сессионного токена нет; локальные инструменты (CEF-мост, curl/PowerShell) продолжают работать.
- Сборка BetterSteamTools компилируется **без** автообновления (`-DOST_ENABLE_UPDATER=OFF`), версия `v1.1.1-btl`; `install.ps1` также записывает `[update] enabled = false` в `opensteamtool.toml`.
- Диагностика `PicsDiag` (дамп жёстко заданного приложения и логирование токенов) отключена даже в сборках `-Logging`, токены никогда не попадают в логи.

---

## Ограничения

- **Лимит lua.tools**: 25 загрузок в день ограничиваются сервером lua.tools (на аккаунт; действует для lua и zip-файлов исправлений из `/api/denuvo/download`). BetterLuaTools **не обходит** его; фолбэки лишь переиспользуют уже скачанное на этом компьютере. Никогда не скачанный zip исправления требует суточного сброса или подписки Supporter в lua.tools.
- **Страница игры в BPM** опирается на внутренности GamepadUI (`m_Tree`, `Ctor(tree, parent, ring)`, `layout` 0/1); скрипт ищет главную кнопку по структурным признакам (узел `autoFocus` + `overview.appid`) с запасным списком слов на разных языках. Крупные изменения Valve могут потребовать правок в `frontend/luatools-bpm.js`.
- **`Invalid content configuration` / 0 usable depots**: причина — отсутствие/смена appinfo в живом кэше PICS сразу после горячего добавления. Защита `BuildDepotDependency` валит вызов, а self-heal переоценивает приложение каждые 2 с до ~90 с, пока appinfo не придёт; затем штатная загрузка продолжается. Если не помогло — **Перезапустить Steam**.
- **BetterSteamTools зависит от паттернов `steam-monitor`** для используемой сборки Steam (автоматически скачиваются в `<Steam>\opensteamtool\pattern|ipc`). Если Steam обновится и хук исчезнет, он пропускается без падения, но горячее добавление может перестать работать до публикации новых паттернов upstream.
- **`dwmapi.dll` должен быть парным к `OpenSteamTool.dll`** (встроенный `ProxyHeal` перезапишет несовпадающий файл при следующем запуске). Никогда не используйте Debug-версию `dwmapi.dll` в корне Steam.
- **Автообновление**: тихое автообновление приложения LuaTools отключено в пропатченной DLL; официальный плагин может обновляться свободно (мод использует `bpm-mod\`). После ручного обновления приложения LuaTools запустите `install.ps1 -Force` снова; после официального обновления BetterSteamTools поверх нашего — запустите `install.ps1`.
- **Троттлинг таймеров в CEF магазина BPM** (`visibilityState = "hidden"`): поэтому полифилл доставляет ответы через `__ltDeliver`, начальный фокус окон синхронен, а окно магазина синхронно выбирает «Открыть страницу игры».
- **Геймпад**: виртуальный геймпад (ViGEm/XInput) не виден в `navigator.getGamepads()` внутри CEF BPM; события приходят как `vgp_*`, а нативная навигация использует дерево фокуса GamepadUI. В настольном магазине остаётся старый сканер/Gamepad API.
- **Исправления только с манифестом** не имеют отката (нет резервных копий lua/манифестов).
- **Только Steam для Windows**; проверено на Steam от декабря 2026 (build 1797911173).

---

## Структура репозитория

```
src/                      C#-код LuaTools 1.3.4 + моды BetterLuaTools (ветка betterluatools)
tests/                    .NET-тесты LuaTools (включая BigPictureNavigationTests)
install.ps1               установщик (LuaTools + BetterSteamTools, полная проверка, резервные копии, -Bootstrap)
uninstall.ps1             деинсталлятор (восстанавливает копии, удаляет созданный TOML, сохраняет режим BPM)
installer/
  BetterLuaTools.iss      script do Inno Setup 6 que gera o BetterLuaTools-win-Setup.exe
frontend/
  luatools-bpm.js         внедряется в GamepadUI (строка кнопок, окна, исправления, добавление)
  luatools.js             внедряется в магазин (кнопка/окно + контроллер оверлеев)
bst/
  btl-hotadd.patch        патч BetterSteamTools (hot-add/hot-remove, блокировки, self-heal, updater off)
  build-bst-release.ps1   собирает пропатченный BetterSteamTools (клонирует upstream, патч, CMake+Ninja)
scripts/
  Test-InstallScripts.ps1 изолированные (моковые) тесты install.ps1/uninstall.ps1
  New-Installer.ps1      gera o instalador .exe (ISCC + prerequisitos oficiais embutidos)
doc/                      документация (архитектура, установка, сборка, аудит; на английском)
THIRD-PARTY-NOTICES.md    лицензии и благодарности третьих сторон (прочтите перед распространением)
CHANGELOG.md              история версий
LICENSE                   лицензия MIT LuaTools (сохранена от upstream)
```

Создаются локально и **не коммитятся**: `build/`, `backup/`, `dist/`, `bin/`, `obj/`.

---

## Документация (на английском)

- [doc/ARCHITECTURE.md](doc/ARCHITECTURE.md) — внутреннее устройство: компоненты, HTTP-маршруты, CEF-мост, очередь загрузок, исправления, патч BetterSteamTools, фронтенды, безопасность.
- [doc/INSTALL.md](doc/INSTALL.md) — установка, удаление, резервные копии, параметры, автообновление, устранение неполадок.
- [doc/BUILD.md](doc/BUILD.md) — требования, сборка C# и C++, тесты, упаковка релиза.
- [doc/AUDIT.md](doc/AUDIT.md) — результаты аудита (фронтенд, бэкенд, BST, скрипты) и исправления.
- [doc/LuaTools-README.original.md](doc/LuaTools-README.original.md) — оригинальный README LuaTools.

---

## Лицензия и благодарности

- Базовый код LuaTools распространяется под **MIT** (`LICENSE`, Copyright (c) 2026 LuaTools) и остаётся MIT в этом форке.
- Собственные изменения BetterLuaTools (скрипты установки, `frontend/luatools-bpm.js`, правки `frontend/luatools.js`, документация и исправления в `src/`) публикуются под **MIT**.
- `bst/btl-hotadd.patch` — патч, производный от **BetterSteamTools / OpenSteamTool** (**GPL-3.0**): патч и собранные DLL (`OpenSteamTool.dll`/`dwmapi.dll`) распространяются под GPL-3.0. См. [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) и [licenses/GPL-3.0.txt](licenses/GPL-3.0.txt).
- `frontend/luatools.js` происходит от публичного плагина [madoiscool/ltsteamplugin](https://github.com/madoiscool/ltsteamplugin) (файл лицензии в upstream на момент публикации не найден); автор указан, файл сохранён для совместимости — см. [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Благодарности: [madoiscool/LuaTools](https://github.com/madoiscool/LuaTools), [madoiscool/BetterSteamTools](https://github.com/madoiscool/BetterSteamTools), [OpenSteam001/OpenSteamTool](https://github.com/OpenSteam001/OpenSteamTool), [madoiscool/ltsteamplugin](https://github.com/madoiscool/ltsteamplugin), [madoiscool/steam-monitor](https://github.com/madoiscool/steam-monitor), [IlluminaeX/luatools-tools](https://github.com/IlluminaeX/luatools-tools) и [swwayps/luatools-moon](https://github.com/swwayps/luatools-moon).

---

**Примечание**: проект изменяет локальное поведение клиента Steam и LuaTools. Используйте его только с играми/лицензиями, на которые у вас есть право, соблюдая условия обслуживания Steam и законодательство вашей страны. Проект не размещает и не распространяет игровой контент и не обходит ограничения сторонних серверов.