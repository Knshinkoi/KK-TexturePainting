# KK Texture Painting

Texture Painting is a free BepInEx plugin for painting characters, clothing, accessories and Studio items in Koikatu. Paint directly on a 3D model or on its flat 2D texture. Both views edit the same layer, so you can draw a design in 2D and check how it sits on the garment in 3D.

**Open or close the painter with Left Ctrl + Left Shift + F10** in Character Maker or CharaStudio. For a first project, try adding a small design to a jacket as described below.

## Install

1. Close Koikatu and CharaStudio. Your KK installation needs BepInEx, KKAPI and ExtensibleSaveFormat from BepisPlugins. Install KK Material Editor if you want to keep finished textures on a character card, outfit or Studio item.
2. Download the KK plugin ZIP from [Releases](https://github.com/Knshinkoi/KK-TexturePainting/releases) and extract it into the game folder, alongside `Koikatu.exe`. If you have the all-editions bundle, open it first and extract only the ZIP for your game and language.
3. Check that `KK_TexturePainting.dll` and `TexturePaintingGpu.dll` sit together in `BepInEx/plugins/TexturePainting/`. If you previously used the full Clothing Fit plugin, back up and disable its DLL before starting the standalone painter. The two plugins register the same character data controller.

## Paint your first garment

1. Load a character in Maker, or select a character in the Studio scene tree. To paint a Studio prop, select that item in the tree instead.
2. Open the painter. Under **Projects**, enter a name and choose **Create project**. You can also select an existing project to preview its textures and choose which ones to open.
3. In **Work → Painting targets**, pick the garment, mesh and material slot. For a jacket design, start with **Main texture → Paint color**. Hovering over a mesh or material in the list highlights it on the model.
4. In **Layers**, choose an editable layer or press **Add**. Turn editing on, choose **Paint (Q)**, pick a color and drag on the jacket or the 2D texture. Hold **Left Alt** to move the game camera. **Ctrl + Z** undoes a stroke.
5. Choose **Save project** to keep your layers. For automatic saves, tick **Autosave** beside it and choose **2**, **5**, or **10 minutes**. Each project remembers its setting. To wear the painted jacket after closing the project, send its texture to **Material Editor**, then save the character card, outfit or Studio scene.

## What you can do

- **Paint a custom shader texture.** Use the silver arrow beside the texture tabs and enter the slot name from Material Editor, such as `HeightTex`. Paint or bake Noise into RGB or an individual channel. With several materials checked, painting uses the same slot name on each eligible material. **Select by color → Match colors from** can read this map while you paint another texture. Open custom maps before moving a UV island so its artwork moves with the compatible maps.
- **Paint and retouch.** Use a brush for individual strokes or **Drag paint** to fill a rectangle with sharp or soft edges. **Clone** copies a detail from another spot. Its **Heal** option blends the copied fabric detail into the surrounding color. **Also paint the lining** lets a 3D stroke reach the inside of a garment when you paint color or transparency.
- **Work with layers and selections.** Import an image as a decal, transform or tile a pattern inside a selection, or repeat it along a path on the model. **Image file → Project across checked garments** puts one image on the model like a slide projector: each checked garment takes its part inside its own UVs, as a new layer, and one Undo removes them all. Layer masks let you hide and restore artwork. **Clip to layer below** is useful for keeping shading inside a logo.
- **Paint several pieces together.** Enable **Paint across multiple meshes** and check the pieces you want. A 3D stroke can cross the checked pieces. The 2D canvas shows one texture at a time. Use the arrows above the layer list to switch between their stacks. Pieces that share a texture also share its layers.
- **Project body normals onto clothing.** Select the garment and material in **Painting targets**, then open **Layers → Bake effects → Project body normals**. Choose the body map and the receiving garment map independently. Preview the result, adjust how far the projection reaches beneath the fabric, then choose **Keep as layer**.
- **Add surface detail.** In **Layers → Bake effects**, turn a selection or painted shape into raised or recessed detail on a normal map, add grain with **Noise**, or place a gradient between two points on the model. Preview the effect and keep it as a layer when it looks right.
- **Reposition a gloss highlight.** In **Gloss accents**, choose **Place highlight** and click the model again to move the highlight. Each click updates the same preview. Choose **Keep as layer** or **Discard** to resume painting or start another effect.
- **Inspect textures and edit UVs.** **View raw texture on 3D** shows the colors of the texture you are editing, which is especially useful for masks. A guide texture gives you a reference to trace. In the UV editor, turn on **UV checker on 3D** and adjust **Grid size** to see where a pattern stretches on the fabric. If two sleeves share the same texture space, choose **Islands**. Hover over the sleeve on the model to highlight its UV island in both views. Turn on **Show UV overlaps** and select a sleeve to see exactly where it shares texture space. Pink marks those areas on the texture and on the other pieces that use them. Use **Make room for selected island** to separate them, or place one yourself and choose **Copy texture to moved UVs**. Both commands keep the fabric, painted layers and layer masks aligned. You can still hide a logo, adjust its mask or paint either sleeve independently.

Open **Paint tools → Shortcut guide** for gestures that apply to the current tool. With **Paint** active, hold the right mouse button and drag sideways to adjust stroke opacity, or vertically to adjust softness.

## Save, export or apply your work

Open **Work → Save and export** and choose the action for the result you want.

| What you want to keep | What to do |
| --- | --- |
| An editable project you can return to | Choose **Save project**. Reopen it from **Projects** to keep working with its layers, UV edits and painted vertex normals. |
| A PNG you can use elsewhere | Choose **Export PNG**. **Finished texture** includes the base texture and visible layers. **Layers only** combines the visible paint on the current texture into one transparent overlay. |
| Finished textures on a character or Studio item | Review the textures under **Material Editor**, send them, then save the character card, outfit or Studio scene. |
| Edited UVs or vertex normals on the character | Under **Character mesh edits**, choose **Send UV changes to character** or **Send normal changes to character**, then save the card or scene. If you also moved texture pixels with the UVs, send those textures to Material Editor too. |

The default project folder is `UserData/clothing fit plugin/texture painting/` inside the game folder. In **Projects → Storage locations**, you can open or change the folders for projects, PNG exports, brushes and border patterns. **Bake effects → Pattern border** reads PNG and JPG images from the border patterns folder and saves captured patterns there.

## Build from source on Windows

The scripts in this repository build the **English KK edition**. The C# plugin uses assemblies from your own modded Koikatu installation. The native GPU helper compiles the painting shaders for Direct3D 11.

**Prerequisites**

- A Koikatu installation with both Character Maker and CharaStudio. The managed build reads `Koikatu_Data/Managed/`, `CharaStudio_Data/Managed/`, BepInEx (including Harmony), KKAPI and ExtensibleSaveFormat.
- The .NET Framework C# compiler at `%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe`.
- Visual Studio C++ Build Tools with the **Desktop development with C++** workload and x64 MSVC tools. Install a Windows SDK that includes `fxc.exe` and the x64 Direct3D 11 libraries.

From the repository root, run these two commands in PowerShell. Replace the example path with the folder containing your `Koikatu.exe`.

```powershell
.\source\build.ps1 -GameRoot 'C:\Games\Koikatu'
.\native\build.ps1
```

[The managed build](source/build.ps1) compiles against both Studio and Maker. [The native build](native/build.ps1) finds the installed MSVC toolset and Windows SDK, compiles the shaders and links the GPU helper. Some shader variants take several minutes to compile before the next progress message appears. Both scripts write to `build/`.

If you already have the generated shader headers from a matching build, you can reuse them with `.\native\build.ps1 -VerifiedShaderCache 'C:\path\to\headers'`. The script checks the shader sources and cached headers against the repository's hash manifest before using them.

To try your build, close the game and Studio, then copy these two files into `BepInEx/plugins/TexturePainting/`.

```text
build/KK_TexturePainting.dll
build/TexturePaintingGpu.dll
```

The extra `KK_TexturePainting.MakerCompileCheck.dll` verifies that the managed source compiles against Maker. Leave it in the build folder. To check the installation, open Maker, load a character and press **Left Ctrl + Left Shift + F10**.
