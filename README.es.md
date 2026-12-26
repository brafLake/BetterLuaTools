# BetterLuaTools

**Un fork de [LuaTools](https://github.com/madoiscool/LuaTools) (basado en v1.3.4) que lleva LuaTools al Big Picture (GamepadUI) de Steam — totalmente controlable con mando — y añade/elimina juegos y aplica/revierte correcciones de juegos sin reiniciar Steam.**

**Idioma:** [English](README.md) · [Português (Brasil)](README.pt-BR.md) · **Español** · [简体中文](README.zh-CN.md) · [Русский](README.ru.md)

Este repositorio **es un fork de LuaTools**: el código C# en `src/` es LuaTools 1.3.4 con los cambios de BetterLuaTools ya aplicados en la rama `betterluatools`, y los archivos del mod (instaladores, frontends inyectados, el parche de BetterSteamTools, pruebas y documentación) están en la raíz del repositorio. (GitHub no tiene traducción nativa del README por repositorio: cada idioma es un archivo README separado, enlazado arriba; la documentación detallada en `doc/` está en inglés.)

---

## Qué es

[LuaTools](https://github.com/madoiscool/LuaTools) es un cliente de Windows (WPF/.NET 8) que gestiona archivos `.lua` en el `stplug-in` de Steam y trae un plugin que inyecta un botón «Añadir mediante LuaTools» en las páginas de la tienda. [BetterSteamTools](https://github.com/madoiscool/BetterSteamTools) (fork de OpenSteamTool) es la DLL que hace que Steam cargue esos luas y aplica overrides de manifiestos.

**BetterLuaTools** integra ambos y añade:

1. **Interfaz de LuaTools dentro del Big Picture (GamepadUI)** — una fila de botones en la página de cada juego de la biblioteca, justo debajo de Jugar/Instalar/Comprar, navegable con mando:
   - **Añadir mediante LuaTools** / **Eliminar mediante LuaTools**
   - **Corregir mediante LuaTools** (correcciones de LuaTools: Denuvo, Online-Fix, Rockstar, genéricas…)
   - **Reiniciar Steam** (vuelve al Big Picture y reabre la página del juego)
2. **Hot-add / hot-remove** — el parche `bst/btl-hotadd.patch` hace que añadir o quitar un `.lua` con Steam abierto actualice la biblioteca y el instalador nativo **al instante**, tanto en Big Picture **como** en el modo escritorio, sin reiniciar Steam.
3. **Correcciones desde Big Picture** — elegir, aplicar (con modal de progreso y cancelación), revertir y ver el estado aplicado, usando el mismo flujo que la app de escritorio (`DownloadQueue` + `ManifestJobFactory`).
4. **Abrir la página del juego** — tras añadir, el juego entra en la biblioteca en caliente y el mod abre su página nativa en Big Picture (`OpenSteamAppPage`).
5. **Fallbacks locales sin conexión** — cuando lua.tools rechaza una descarga (p. ej. su cuota de 25/día), el flujo de añadir y el slot `manifest` de una corrección reutilizan lo que ya existe en esta máquina (`luavault` y `fixcache`), sin peticiones de red.
6. **Robustez y seguridad** — backend local con comprobación de método HTTP y bloqueo CSRF, puente CEF concurrente con timeouts, colas serializadas, bloqueos C++ en BetterSteamTools, cancelación/encadenado de correcciones corregidos y una auditoría completa (ver [doc/AUDIT.md](doc/AUDIT.md)).

La carpeta del plugin oficial de LuaTools (`%APPDATA%\LuaToolsGui\plugin\`) **no se modifica nunca**: la DLL parcheada prefiere los archivos de `%APPDATA%\LuaToolsGui\bpm-mod\`, así que actualizar/reinstalar el plugin no deshace la interfaz del mod.

---

## Funciones

### Página del juego en Big Picture
- Fila vertical de botones creada a partir de clones de los botones nativos y registrada como nodos reales del árbol de navegación de GamepadUI (`layout: 1`): D-pad arriba/abajo recorre la columna, A activa, B cancela diálogos.
- La fila solo aparece cuando el backend confirma si el juego ya está añadido (sin parpadeo Añadir → Eliminar → Eliminar+Corregir) y conserva el foco del mando en el mismo botón cuando se vuelve a montar.
- Botones y textos localizados en portugués (Brasil) e inglés.

### Correcciones
- La lista siempre se consulta de nuevo al backend al abrir (`GetGameFixes` con timeout; las respuestas inválidas conservan la caché y se reintenta en ~3 s).
- Una corrección: detalle directo; varias: selector. El detalle muestra la descripción en texto plano, lo que se aplicará (manifiesto `.lua` y/o archivos extraídos en la carpeta del juego con copias de seguridad) y botones Aplicar/Revertir/Cancelar.
- **Aplicar está encadenado**: primero el manifiesto (lua versionado instalado en `stplug-in`, hot reload); solo cuando termina con éxito se encolan y extraen los archivos del fix (registro de reversión en `.luatools-fix/<hash>.json`). El estado refleja la transición.
- **Modal de progreso**: **Ocultar** es el botón predeterminado (A solo cierra el modal; el botón de la fila lo reabre); **Cancelar** queda a la derecha, con estilo de peligro. El sondeo empieza ya en «Iniciando corrección…», con contador de errores y timeouts.
- **Cancelar confirma el estado real** con `GetGameFixStatus`: si ya terminó muestra «aplicada», si ya falló muestra el error real y solo entonces confirma «cancelada». Cada flujo pertenece a un appid.
- **Revertir** se serializa con las instalaciones (mismo gate de la cola) y se rechaza si hay un trabajo activo; los avisos solo aparecen en el juego que inició la reversión.
- Las correcciones solo de manifiesto reciben un marcador de «aplicada» en `%APPDATA%\LuaToolsGui\fixstate` (no tienen reversión); las correcciones con archivos exigen el juego instalado; un fix que aplicó 0 archivos no deja registro/índice falsos.

### Añadir / eliminar en caliente
- **Añadir desde el botón de la página**: FastFetch descarga directamente o abre el selector de fuentes; al terminar, el diálogo «¡Juego añadido!» ofrece **Abrir página del juego** (ya seleccionado para el mando) y **Después**.
- **Eliminar** borra el `.lua` de `stplug-in` y BetterSteamTools quita la licencia al instante; el diálogo ya no pide reinicio.
- **Cancelar** durante la comprobación aborta la comprobación en curso; `/remove` también cancela un add en curso; cancelar durante la instalación detiene entre archivos.
- El sondeo de add tolera JSON inválido (cuenta como error; 12 errores = fallo) y un backend reiniciado/estado perdido (`stateAvailable:false` → falla tras unos sondeos en vez de quedarse en «Comprobando disponibilidad…»).

### Tienda dentro de Big Picture
- Botón **Añadir mediante LuaTools** en las páginas de la tienda con su propio popup, controlado con eventos `vgp_*` (D-pad mueve, A activa, B/X/Esc cierra). Al terminar, el botón **Abrir página del juego** se crea y se selecciona automáticamente; si la página no se abre, el popup muestra el error y no se cierra.
- El controlador de overlays resincroniza la selección cuando aparecen/desaparecen filas accionables, ignora filas no clicables y borra marcas de foco antiguas (un solo botón resaltado). En escritorio sigue activo el escáner/Gamepad API heredado; en BPM se desactiva mientras el controlador `vgp` está activo.

### Modo escritorio
- El parche de BetterSteamTools actualiza al instante la biblioteca e inicio del cliente de escritorio (Big Picture y escritorio comparten el flujo de resúmenes).
- La app LuaTools de escritorio conserva todas sus pantallas (Fixes/Downloads usan el mismo flujo y fallbacks).

### Fallbacks sin conexión
- **luavault** (`%APPDATA%\LuaToolsGui\luavault\<appid>`): en add usa la variante `default` ya descargada; en el slot `manifest` de una corrección usa la variante `build` cuyo `BuildId` coincide con el nombre del archivo **o** con el título de la corrección.
- **fixcache** (`%APPDATA%\LuaToolsGui\fixcache\<appid>\<clave-fix>\<slot>.<ext>`): cada descarga de corrección exitosa se copia ahí; si el servidor falla después (cuota, red o timeout) se usa la caché sin nueva petición.
- **Ryuu's Manifest (fallback/alternativa opcional)**: en *Configuración > Ryuu's Manifest*, conecta con Discord (`generator.ryuu.lol/login?next=/api` — hay que estar en el servidor Discord de Ryuu), copia el `auth_key` que aparece en `/api` y pégalo en el campo; elige el proveedor (**lua.tools primero con Ryuu como fallback** [predeterminado], **Ryuu primero** o **nunca usar**). Si lua.tools falla (p. ej. cuota de 25/día) y no hay copia en luavault, el `.lua` se descarga de Ryuu (`GET /api/download/{appid}?file_type=lua`, `X-Auth-Key`; si no existe, se pide generación una vez con `/request?appid=` y se reintenta). Con el `auth_key` configurado, los **fixes de Ryuu** para juegos instalados también aparecen en la lista de correcciones del BPM (`generator.ryuu.lol/files/fixes.json`; descarga en `/fixes/<archivo>.zip` con la clave, caché en `fixcache` y reversión por el mismo mecanismo). El plan gratis de Ryuu da 50 descargas/día, con sus límites y términos: es otro proveedor elegido por ti y no elude la cuota de lua.tools.
- Sin ninguno de esos archivos, la descarga depende de lua.tools (ver Limitaciones).

---

## Cómo funciona (resumen)

1. **Inyección**: cada ~1 s `CefInjectorService` consulta `http://127.0.0.1:8080/json`, inyecta `luatools-bpm.js` en la ventana GamepadUI y `luatools.js` en páginas `store.steampowered.com` cuando falta `__LuaToolsBpmReady` / `__LuaToolsReady` (sobrevive a navegación SPA).
2. **Puente RPC**: los scripts llaman a `window.Millennium.callServerMethod("luatools", método, args)`. El polyfill guarda la llamada en `_pending` con timeout de 25 s; el inyector reclama las pendientes de forma atómica, ejecuta el método contra una ruta HTTP local y entrega la respuesta llamando a `__ltDeliver(id, respuesta)` en la página (sin temporizadores, que el CEF de Big Picture estrangula).
3. **Hot reload de `.lua`**: crear/borrar un archivo en `config/stplug-in` (o editar `opensteamtool.toml`) hace que los file watchers de BetterSteamTools reprocesen los luas (`LuaConfig`), actualicen el paquete 0 (`NotifyLicenseChanged`), fuerzen una recarga completa de la biblioteca en el callback `AppLicensesChanged_t`, toquen las apps cambiadas en SteamUI (`QueueTouch`), oculten apps eliminadas (`QueueRemoval` borra `OwnershipFlags`) y restauren las flags al volver a añadirlas (`CancelRemoval`).
4. **Correcciones**: `/fixes/{appid}` consulta la API de lua.tools y devuelve `applied`, `canApply`, `canRevert`, `active`. Aplicar encola el manifiesto y encadena los archivos del fix; revertir usa el registro de copias.

Detalles completos (en inglés): [doc/ARCHITECTURE.md](doc/ARCHITECTURE.md) y [doc/AUDIT.md](doc/AUDIT.md).

---

## Instalación

### Usuarios finales (instalador .exe — al estilo del instalador oficial de LuaTools)

1. Descarga **`BetterLuaTools-win-Setup.exe`** de la última Release y haz doble clic (acepta el UAC).
2. El setup es un instalador único y autocontenido: extrae BetterLuaTools en `Program Files\BetterLuaTools`, **incluye los requisitos oficiales sin modificar** (zip portable de LuaTools 1.3.4 y zip Release de BetterSteamTools v1.1.1) y ejecuta `install.ps1 -Bootstrap` elevado — no hay que descargar nada aparte:
   - si falta **LuaTools 1.3.4**, se instala primero la build oficial incluida;
   - si faltan los DLL oficiales de **BetterSteamTools** en la carpeta de Steam, se coloca primero la release oficial incluida (se convierten en las copias de seguridad);
   - se guardan los originales, se instalan el `LuaTools.dll` parcheado + frontends `bpm-mod`, Steam recibe `OpenSteamTool.dll`/`dwmapi.dll` parcheados y `[update] enabled = false`, y LuaTools + Steam (Big Picture) se reinician como el usuario normal del escritorio.
3. Requisitos: Windows 10/11 x64, Steam, permisos de administrador (UAC), ningún juego en ejecución. Si Steam estaba abierta se cierra y se relanza en Big Picture (`-gamepadui`); si algo falla después de cerrarla, se relanza automáticamente.
4. **Desinstalar**: *Configuración > Aplicaciones* de Windows (o el acceso directo *Desinstalar BetterLuaTools* del menú Inicio). El desinstalador ejecuta primero `uninstall.ps1` (restaura el `LuaTools.dll` original, los DLL de Steam y `opensteamtool.toml`, borra el TOML creado desde cero, relanza LuaTools/Steam en el modo original) y después elimina `Program Files\BetterLuaTools`.

Los mismos scripts están en la raíz del repositorio para uso avanzado (PowerShell como administrador):

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Bootstrap
# opciones: -SkipSteamTools (solo LuaTools) | -SteamDir "D:\Steam" | -Force
powershell -ExecutionPolicy Bypass -File .\uninstall.ps1
```

Guía completa (en inglés): [doc/INSTALL.md](doc/INSTALL.md).


### Desde el código fuente

```powershell
# 1) LuaTools (este fork): compila la DLL parcheada en build\
dotnet build src\LuaToolsGui\LuaToolsGui.csproj -c Release -o build

# 2) BetterSteamTools parcheado: clona el upstream, aplica bst\btl-hotadd.patch y compila
powershell -ExecutionPolicy Bypass -File .\bst\build-bst-release.ps1

# 3) instala (necesita build\LuaTools.dll y build\bst\*.dll)
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

Requisitos y detalles (en inglés): [doc/BUILD.md](doc/BUILD.md).

---

## Controles en Big Picture

| Contexto | Acción | Control |
| --- | --- | --- |
| Página del juego | Bajar del botón principal a la fila LuaTools | D-pad abajo / stick |
| Fila LuaTools (columna) | Recorrer Añadir/Eliminar, Corregir, Reiniciar | D-pad arriba/abajo |
| Fila LuaTools / modales | Activar | A |
| Modales (botones en fila) | Cambiar de botón | D-pad izquierda/derecha |
| Modal de progreso de corrección | «Ocultar» es el predeterminado (A solo oculta; el botón de la fila reabre); «Cancelar» está a la derecha | D-pad derecha + A |
| Popup de add en la tienda (éxito) | «Abrir página del juego» ya está seleccionado; «Cerrar» a la izquierda | A / D-pad izquierda |
| Modales | Cancelar / volver (en el progreso, oculta el modal) | B o Esc |
| Selector de fuentes (FastFetch off) | Elegir fuente (el foco sale de Cancelar cuando aparecen las fuentes) | D-pad + A |
| Overlays en la tienda | Mover / activar / cerrar | D-pad / A / B o X |

---

## Seguridad

- El backend HTTP escucha solo en `127.0.0.1:6767` y **comprueba el método HTTP de cada ruta** (GET para lecturas/estado, POST para acciones) y **rechaza llamadas cross-site** (`Sec-Fetch-Site`/`Origin` de sitios externos → 403). Se eliminó `Access-Control-Allow-Origin: *`. Una página web cualquiera ya no puede disparar `/remove/{appid}`, `/add/{appid}`, `/fixes/.../apply`, etc. mediante `<img>`/`fetch`.
- No hay token de sesión; las herramientas locales (puente CEF, curl/PowerShell) siguen funcionando.
- La compilación de BetterSteamTools excluye el auto-actualizador (`-DOST_ENABLE_UPDATER=OFF`) con versión `v1.1.1-btl`; `install.ps1` también escribe `[update] enabled = false` en `opensteamtool.toml`.
- El diagnóstico `PicsDiag` (volcado de app fija y registro de tokens) queda compilado fuera incluso en builds `-Logging`, y los tokens nunca se registran en los logs.

---

## Limitaciones

- **Cuota de lua.tools**: el límite de 25 descargas/día lo aplica el servidor de lua.tools (por cuenta; vale para luas y zips de corrección de `/api/denuvo/download`). BetterLuaTools **no** lo evade; los fallbacks solo reutilizan archivos ya presentes en esta máquina. Un zip de corrección nunca descargado necesita el reinicio diario o una suscripción Supporter en lua.tools.
- **Página del juego en BPM** depende de internals de GamepadUI (`m_Tree`, `Ctor(tree, parent, ring)`, `layout` 0/1); el script encuentra el botón principal por señales estructurales (nodo `autoFocus` + `overview.appid`) con reserva por palabras en varios idiomas. Cambios grandes de Valve pueden requerir ajustes en `frontend/luatools-bpm.js`.
- **`Invalid content configuration` / 0 usable depots**: causado por appinfo ausente/en cambio en la caché viva de PICS justo tras un hot-add. La guarda de `BuildDepotDependency` falla la llamada y el self-heal reevalúa la app cada 2 s hasta ~90 s; la descarga nativa luego continúa. Si persiste, usa **Reiniciar Steam**.
- **BetterSteamTools depende de los patrones de `steam-monitor`** para la build de Steam en uso (se descargan solos a `<Steam>\opensteamtool\pattern|ipc`). Si Steam se actualiza y un hook deja de existir, se omite sin fallo, pero el hot-add puede dejar de funcionar hasta que el upstream publique patrones nuevos.
- **`dwmapi.dll` debe ser el que acompaña a `OpenSteamTool.dll`** (el `ProxyHeal` integrado lo reescribe en el siguiente arranque si difiere). Nunca uses un `dwmapi.dll` Debug en la raíz de Steam.
- **Auto-actualización**: la auto-actualización silenciosa de la app LuaTools está desactivada en la DLL; el plugin oficial puede actualizarse libremente (el mod usa `bpm-mod\`). Una actualización manual de la app LuaTools requiere ejecutar `install.ps1 -Force` de nuevo; una actualización oficial de BetterSteamTools encima de la nuestra reemplaza las DLL — ejecuta `install.ps1` de nuevo.
- **Temporizadores estrangulados en el CEF de la tienda de BPM** (`visibilityState = "hidden"`): por eso el polyfill entrega respuestas vía `__ltDeliver`, el foco inicial de los modales es síncrono y el popup de la tienda selecciona «Abrir página del juego» de forma síncrona.
- **Mando**: el mando virtual (ViGEm/XInput) no aparece en `navigator.getGamepads()` dentro del CEF de BPM; los eventos llegan como `vgp_*` y la navegación nativa usa el árbol de foco de GamepadUI. Las páginas de tienda de escritorio conservan el escáner/Gamepad API heredado.
- **Correcciones solo de manifiesto** no tienen reversión (no hay copias de lua/manifiestos que restaurar).
- **Solo Steam para Windows**; probado con Steam de diciembre de 2026 (build 1797911173).

---

## Estructura del repositorio

```
src/                      código C# de LuaTools 1.3.4 + mods de BetterLuaTools (rama betterluatools)
tests/                    pruebas .NET de LuaTools (incluye BigPictureNavigationTests)
install.ps1               instalador (LuaTools + BetterSteamTools, pre-flight completo, copias, -Bootstrap)
uninstall.ps1             desinstalador (restaura copias, quita TOML generado, conserva modo BPM)
installer/
  BetterLuaTools.iss      script do Inno Setup 6 que gera o BetterLuaTools-win-Setup.exe
frontend/
  luatools-bpm.js         inyectado en GamepadUI (fila de botones, modales, correcciones, add)
  luatools.js             inyectado en la tienda (botón/popup + controlador de overlays)
bst/
  btl-hotadd.patch        parche de BetterSteamTools (hot-add/hot-remove, locks, self-heal, updater off)
  build-bst-release.ps1   compila BetterSteamTools parcheado (clona upstream, aplica parche, CMake+Ninja)
scripts/
  Test-InstallScripts.ps1 pruebas aisladas (mockeadas) de install.ps1/uninstall.ps1
  New-Installer.ps1      gera o instalador .exe (ISCC + prerequisitos oficiais embutidos)
doc/                      documentación (arquitectura, instalación, compilación, auditoría; en inglés)
THIRD-PARTY-NOTICES.md    licencias y créditos de terceros (leer antes de redistribuir)
CHANGELOG.md              historial de versiones
LICENSE                   licencia MIT de LuaTools (mantenida del upstream)
```

Generados localmente y **no versionados**: `build/`, `backup/`, `dist/`, `bin/`, `obj/`.

---

## Documentación (inglés)

- [doc/ARCHITECTURE.md](doc/ARCHITECTURE.md) — interioridades: componentes, rutas HTTP, puente CEF, cola de descargas, correcciones, parche de BetterSteamTools, frontends, seguridad.
- [doc/INSTALL.md](doc/INSTALL.md) — instalar, desinstalar, copias, opciones, auto-actualización, resolución de problemas.
- [doc/BUILD.md](doc/BUILD.md) — requisitos, compilar C# y C++, pruebas, empaquetar release.
- [doc/AUDIT.md](doc/AUDIT.md) — hallazgos de auditoría (frontend, backend, BST, scripts) y correcciones.
- [doc/LuaTools-README.original.md](doc/LuaTools-README.original.md) — README original de LuaTools.

---

## Licencia y créditos

- El código base de LuaTools es **MIT** (`LICENSE`, Copyright (c) 2026 LuaTools) y sigue siendo MIT en este fork.
- Los cambios propios de BetterLuaTools (scripts de instalación, `frontend/luatools-bpm.js`, cambios en `frontend/luatools.js`, docs y correcciones en `src/`) se publican bajo **MIT**.
- `bst/btl-hotadd.patch` es un parche derivado de **BetterSteamTools / OpenSteamTool**, que es **GPL-3.0**: el parche y las DLL generadas (`OpenSteamTool.dll`/`dwmapi.dll`) quedan bajo GPL-3.0. Ver [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) y [licenses/GPL-3.0.txt](licenses/GPL-3.0.txt).
- `frontend/luatools.js` deriva del plugin público [madoiscool/ltsteamplugin](https://github.com/madoiscool/ltsteamplugin) (sin archivo de licencia en el upstream al publicar); crédito a su autor, incluido por interoperabilidad — ver [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Créditos: [madoiscool/LuaTools](https://github.com/madoiscool/LuaTools), [madoiscool/BetterSteamTools](https://github.com/madoiscool/BetterSteamTools), [OpenSteam001/OpenSteamTool](https://github.com/OpenSteam001/OpenSteamTool), [madoiscool/ltsteamplugin](https://github.com/madoiscool/ltsteamplugin), [madoiscool/steam-monitor](https://github.com/madoiscool/steam-monitor), [IlluminaeX/luatools-tools](https://github.com/IlluminaeX/luatools-tools) y [swwayps/luatools-moon](https://github.com/swwayps/luatools-moon).

---

**Aviso**: este proyecto modifica el comportamiento local del cliente Steam y de LuaTools. Úsalo solo con juegos/licencias que tienes derecho a usar, respetando los términos de servicio de Steam y la legislación de tu región. No aloja ni distribuye contenido de juegos ni elude límites de servidores de terceros.