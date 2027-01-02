# NO MORE STEAM RESETS

**BetterLuaTools** es un fork de LuaTools 1.3.4 para **Steam Big Picture (GamepadUI)** y escritorio: **añade, quita y corrige juegos sin reiniciar Steam.**

---

## Las cuatro cosas que importan

### 1. NO MORE STEAM RESETS
Añade o quita un juego de LuaTools directamente en la **página del juego en Big Picture** (o en el popup de la tienda). Con **BetterSteamTools** parcheado (`v1.1.1-btl` hot-add / hot-remove), el juego entra en tu biblioteca y se instala al instante - **sin reiniciar Steam, sin resetear Big Picture**. Funciona en Big Picture y escritorio, con mando (D-pad / A / B).

### 2. NUEVO: BetterOnlineFix, una corrección online hecha en tu PC
¿Tu juego no tiene corrección online, o la que encontraste no funciona? **BetterOnlineFix** crea una en tu propio PC, con un clic, como alternativa a online-fix.

- **Mira el juego, no una lista de nombres.** Lee los archivos del juego para saber cómo funciona su online, así que **los juegos nuevos también entran** si son compatibles.
- **Funciona con** juegos que tienen sus salas en **Steam**, **Epic** (64 bits) o **Photon** (Unity, 64 bits).
- **Para jugar juntos:** todos la aplican y usan la misma versión del juego. Después invita a tus amigos por Steam, como siempre.
- **Se puede deshacer cuando quieras:** los archivos originales se guardan y **Revertir** los devuelve.
- **Dónde está:** en el botón **Corregir** de la página del juego, al final de la lista.

Es nueva y puede no funcionar en todos los juegos; si hay dudas, su descripción lo dice. No se ofrece en juegos con anti-cheat ni con salas en los servidores del propio estudio.

### 3. Soporte total para Big Picture, sin resets
Añade, instala, quita y corrige juegos con el mando, **sin salir de Big Picture y sin reiniciar Steam**. El botón **Corregir** de la página del juego tiene selector de correcciones, detalles, progreso en vivo, cancelar con confirmación real, **aplicar y revertir**. Las correcciones online también vienen del propio **Online-Fix.me**, sin cuenta y sin límite diario. Cada entrada se etiqueta claramente como **BetterOnlineFix**, **Online-Fix.me**, **LuaTools Fix** o **Ryuu's Manifest Fix**. En el **escritorio**, **Corregir** y **Quitar** aparecen en la página del juego de la biblioteca, junto al engranaje. Quitar un juego instalado también lo desinstala.

### 4. Fallback de Ryuu's Manifest: +50 descargas gratis/día
Proveedor opcional para descargas `.lua`, manifiestos y correcciones - **+50 descargas gratis/día** además de las 25/día de lua.tools (proveedor separado, con sus propios límites y términos; la cuota de lua.tools nunca se elude).

- **Configuración > Ryuu's Manifest** (justo debajo de Cuenta): conecta con Discord, copia tu `auth_key` de `generator.ryuu.lol/api`, pégalo y elige **lua.tools primero con fallback Ryuu** (predeterminado), **Ryuu primero** o **nunca usar**.
- Cuando lua.tools alcanza su límite diario y no hay copia local, BetterLuaTools descarga el ZIP completo de manifiestos de Ryuu (pins activos + archivos `.manifest`) y lo instala por el flujo normal.
- Los fixes de Ryuu usan el mismo flujo de aplicar/revertir (entradas `ryuu:<archivo>`).
- Un **popup único en el primer inicio** explica cómo configurarlo.
- Todos los globos en Big Picture siguen **el idioma que está usando Steam** (30 idiomas).

---

## Descargar e instalar

| Archivo | Qué es |
| --- | --- |
| **`BetterLuaTools-win-Setup.exe`** | Instalador de un clic por usuario (estilo del Setup oficial de LuaTools): sin asistente, instala en `%LOCALAPPDATA%\BetterLuaTools`, crea accesos directos en Escritorio + Menú Inicio y abre la app |
| **`BetterLuaTools-win-Portable.zip`** | Opción portable: extrae en cualquier carpeta y ejecuta `BetterLuaTools.exe` |
| `BetterLuaTools-<version>-full.nupkg`, `RELEASES`, `releases.win.json` | Feed Velopack que usa el actualizador de la propia app |

1. Descarga **`BetterLuaTools-win-Setup.exe`** de la Release más reciente y haz doble clic.
2. En el primer inicio, la app aplica BetterSteamTools parcheado a Steam (los archivos originales se guardan en copia y se restauran al desinstalar). Si hay un juego en ejecución, el parche espera al siguiente inicio.
3. Juega: abre la página de un juego en Big Picture y usa **Añadir / Quitar / Corregir** - **sin reiniciar Steam**.

**Requisitos:** Windows 10/11 x64 y Steam. El Setup instala el .NET 8 Desktop Runtime automáticamente si falta. La app no necesita administrador (UAC solo si la carpeta de Steam no permite escritura).

**Desinstalar:** Windows *Configuración > Aplicaciones > BetterLuaTools* (el desinstalador restaura los archivos originales de Steam).

---

## Actualizaciones, compatibilidad y seguridad

- **Las actualizaciones vienen de este repositorio de GitHub**: la app consulta el feed de Releases de `brafLake/BetterLuaTools` (automático al abrir desde Steam y en *Buscar actualizaciones* de Configuración). Cada release incluye la app parcheada + payload, así que **nuestras modificaciones siempre prevalecen** y las nuevas versiones mantienen compatibilidad con LuaTools más reciente.
- **Fallbacks locales**: `luavault`, `fixcache` y `fixstate` reutilizan lo que ya está en tu equipo. Ryuu's Manifest es opcional y separado; su plan gratis permite 50 descargas/día bajo sus propios términos (no afiliado).
- **Archivos de Steam protegidos**: `OpenSteamTool.dll`, `dwmapi.dll` y `opensteamtool.toml` parcheados se respaldan antes y se restauran al desinstalar; la carpeta del plugin oficial de LuaTools no se toca (`bpm-mod` tiene prioridad).

---

## Documentación e idiomas

- [doc/INSTALL.md](doc/INSTALL.md) - instalación, portable, desinstalación, Ryuu, solución de problemas (inglés)
- [doc/ARCHITECTURE.md](doc/ARCHITECTURE.md) - funcionamiento interno (inglés)
- [doc/BUILD.md](doc/BUILD.md) - compilación, release Velopack, sincronización con futuras versiones de LuaTools (inglés)
- [README.md](README.md) - English · [README.pt-BR.md](README.pt-BR.md) - Português · [README.zh-CN.md](README.zh-CN.md) - 简体中文 · [README.ru.md](README.ru.md) - Русский
- [CHANGELOG.md](CHANGELOG.md) · [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)

**Licencia:** MIT para la base LuaTools y los cambios de BetterLuaTools. El parche y las DLL de BetterSteamTools son GPL-3.0. Ryuu's Manifest es un servicio de terceros no afiliado.

> Modifica el comportamiento local de Steam/LuaTools. Úsalo solo con juegos y licencias que tengas derecho a usar, respetando los términos de Steam y las leyes locales. No se aloja ni distribuye contenido de juegos.