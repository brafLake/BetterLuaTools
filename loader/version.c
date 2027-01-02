/*
 * BetterOnlineFix early loader (version.dll)
 *
 * What it is for: Unity opens steam_api64.dll only at the game's first Steam call. In a game that also uses Epic
 * or Photon that can be too late for the online fix. This file opens it as soon as the game starts.
 *
 * Everything it does:
 *   1. It opens <game>_Data\Plugins\x86_64\steam_api64.dll, the one the game itself opens later. Nothing else.
 *   2. Windows looks for version.dll beside the game first, so the calls meant for the real one are handed to it.
 *
 * It does not use the network, the registry or other programs, and it writes no file. It is put in a game only by
 * the person who clicks BetterOnlineFix, and reverting the fix removes it.
 */
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <wchar.h>

/* ---- 2. The functions of the real version.dll ---- */

static FARPROC Real(const char *name)
{
    static HMODULE real;
    if (!real)
    {
        wchar_t path[MAX_PATH];
        UINT n = GetSystemDirectoryW(path, MAX_PATH);
        if (n == 0 || n + 13 > MAX_PATH) return NULL;
        wcscat_s(path, MAX_PATH, L"\\version.dll");
        real = LoadLibraryW(path);
    }
    return real ? GetProcAddress(real, name) : NULL;
}

#define FORWARD(result, name, params, args) \
    result WINAPI Fwd_##name params \
    { \
        typedef result (WINAPI *Fn) params; \
        Fn fn = (Fn)Real(#name); \
        return fn ? fn args : 0; \
    }

FORWARD(BOOL,  GetFileVersionInfoA,        (LPCSTR f, DWORD h, DWORD n, LPVOID d), (f, h, n, d))
FORWARD(BOOL,  GetFileVersionInfoW,        (LPCWSTR f, DWORD h, DWORD n, LPVOID d), (f, h, n, d))
FORWARD(BOOL,  GetFileVersionInfoExA,      (DWORD x, LPCSTR f, DWORD h, DWORD n, LPVOID d), (x, f, h, n, d))
FORWARD(BOOL,  GetFileVersionInfoExW,      (DWORD x, LPCWSTR f, DWORD h, DWORD n, LPVOID d), (x, f, h, n, d))
FORWARD(DWORD, GetFileVersionInfoSizeA,    (LPCSTR f, LPDWORD h), (f, h))
FORWARD(DWORD, GetFileVersionInfoSizeW,    (LPCWSTR f, LPDWORD h), (f, h))
FORWARD(DWORD, GetFileVersionInfoSizeExA,  (DWORD x, LPCSTR f, LPDWORD h), (x, f, h))
FORWARD(DWORD, GetFileVersionInfoSizeExW,  (DWORD x, LPCWSTR f, LPDWORD h), (x, f, h))
FORWARD(BOOL,  VerQueryValueA,             (LPCVOID b, LPCSTR s, LPVOID *v, PUINT n), (b, s, v, n))
FORWARD(BOOL,  VerQueryValueW,             (LPCVOID b, LPCWSTR s, LPVOID *v, PUINT n), (b, s, v, n))
FORWARD(DWORD, VerLanguageNameA,           (DWORD l, LPSTR s, DWORD n), (l, s, n))
FORWARD(DWORD, VerLanguageNameW,           (DWORD l, LPWSTR s, DWORD n), (l, s, n))
FORWARD(DWORD, VerFindFileA,    (DWORD x, LPCSTR f, LPCSTR w, LPCSTR a, LPSTR c, PUINT cn, LPSTR d, PUINT dn), (x, f, w, a, c, cn, d, dn))
FORWARD(DWORD, VerFindFileW,    (DWORD x, LPCWSTR f, LPCWSTR w, LPCWSTR a, LPWSTR c, PUINT cn, LPWSTR d, PUINT dn), (x, f, w, a, c, cn, d, dn))
FORWARD(DWORD, VerInstallFileA, (DWORD x, LPCSTR s, LPCSTR d, LPCSTR sd, LPCSTR dd, LPCSTR c, LPSTR t, PUINT n), (x, s, d, sd, dd, c, t, n))
FORWARD(DWORD, VerInstallFileW, (DWORD x, LPCWSTR s, LPCWSTR d, LPCWSTR sd, LPCWSTR dd, LPCWSTR c, LPWSTR t, PUINT n), (x, s, d, sd, dd, c, t, n))

/* ---- 1. Open the game's steam_api64.dll ---- */

static DWORD WINAPI OpenSteamApi(LPVOID unused)
{
    /* C:\...\Game.exe -> C:\...\Game_Data\Plugins\x86_64\steam_api64.dll, or without x86_64 in older games */
    static const wchar_t *const places[] = { L"_Data\\Plugins\\x86_64\\steam_api64.dll", L"_Data\\Plugins\\steam_api64.dll" };
    wchar_t path[MAX_PATH];
    int i;
    DWORD n = GetModuleFileNameW(NULL, path, MAX_PATH);
    wchar_t *dot = wcsrchr(path, L'.');
    (void)unused;
    if (n == 0 || n >= MAX_PATH || !dot) return 0;
    *dot = 0;
    if (wcslen(path) + 41 > MAX_PATH) return 0;
    for (i = 0; i < 2; i++)
    {
        *dot = 0;
        wcscat_s(path, MAX_PATH, places[i]);
        if (LoadLibraryExW(path, NULL, LOAD_WITH_ALTERED_SEARCH_PATH)) break;
    }
    return 0;
}

BOOL WINAPI DllMain(HINSTANCE self, DWORD reason, LPVOID reserved)
{
    (void)reserved;
    if (reason == DLL_PROCESS_ATTACH)
    {
        HANDLE thread;
        DisableThreadLibraryCalls(self);
        /* A DLL cannot open another from here, so a thread does it right after. */
        thread = CreateThread(NULL, 0, OpenSteamApi, NULL, 0, NULL);
        if (thread) CloseHandle(thread);
    }
    return TRUE;
}
