# KK Texture Painting

A standalone texture painter for Koikatu Character Maker and CharaStudio. Paint on a character in 3D or in the 2D texture view, work with layers, and open painting projects created with Clothing Fit 0.50.72.

## Install

1. Install BepInEx, KKAPI, and ExtensibleSaveFormat for Koikatu. Material Editor and overlay features use their respective mods.
2. Close the game and Studio. If you use the full Clothing Fit plugin, back it up and disable its DLL before enabling the standalone painter. Both editions register the same character data controller.
3. Download `KK_TexturePainting_0.50.72_Standalone.zip` from **Releases** and extract it into the game folder. You should see `KK_TexturePainting.dll` and `TexturePaintingGpu.dll` together in `BepInEx/plugins/TexturePainting/`.
4. Load a character in Maker or select one in Studio. Press **Left Ctrl + Left Shift + F10** to open the painter. If you previously customized the Clothing Fit shortcut, use that shortcut after migration.

## Open an existing project

Open **Projects** and select the saved project. The default project folder is `UserData/clothing fit plugin/texture painting/`. The standalone painter reads the original format and imports existing folder preferences on first launch. Change project, export, and brush paths under **Projects → Folders**.

## Build on Windows

The managed build uses the .NET Framework C# compiler and the game, BepInEx, KKAPI, and ExtensibleSaveFormat assemblies from your local Koikatu installation. The native GPU helper uses Visual Studio C++ Build Tools for x64 and the Windows SDK with `fxc.exe`.

```powershell
.\source\build.ps1 -GameRoot 'C:\Games\Koikatu'
.\native\build.ps1
```

Both scripts write to `build/`. Install `KK_TexturePainting.dll` and `TexturePaintingGpu.dll` together. The additional `KK_TexturePainting.MakerCompileCheck.dll` verifies compilation against Maker and is only a build check.
