# Early loader (version.dll)

A small DLL that BetterOnlineFix puts beside some games. All of its code is in [version.c](version.c), one short file.

**Why it exists.** Unity opens `steam_api64.dll` only at the game's first Steam call. In games that also use Epic or Photon that can be too late for the online fix.

**What it does**
1. Opens the game's own `steam_api64.dll` as soon as the game starts.
2. Hands the calls meant for Windows' `version.dll` to the real one.

**What it does not do.** It does not use the network, the registry or other programs, and it writes no file. It is not packed or obfuscated, and it depends only on `KERNEL32.dll`.

**When it is used.** Only in Unity games with Epic or Photon, only when someone clicks BetterOnlineFix, and never over a `version.dll` the game already has. Reverting the fix removes it.

**Check it yourself.** The one in our package is built from this folder each time a release is made, never added by hand. To build it: `powershell -File loader\build-loader.ps1` (Visual Studio 2022 C++ tools). The same source and compiler version give the same file.
