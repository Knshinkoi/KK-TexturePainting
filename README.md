# Texture Painting for KK and KKS

Texture Painting is a free BepInEx plugin for painting characters, clothing, accessories and Studio items in Koikatu (KK) and Koikatsu Sunshine (KKS). Paint directly on a 3D model or on its flat 2D texture. Both views edit the same layer, so you can draw a design in 2D and check how it sits on the garment in 3D.

**Open or close the painter with Left Ctrl + Left Shift + F10** in Character Maker or CharaStudio. For a first project, try adding a small design to a jacket as described below.

## Install

**Texture Painting 0.50.297** · Choose one ZIP for your game and language. The English and Japanese editions use the same filenames. Installing one replaces the other.

| Game / ゲーム | English | 日本語 |
| --- | --- | --- |
| Koikatu (KK) | [English ZIP](https://github.com/Knshinkoi/KK-TexturePainting/releases/download/v0.50.297/KK_TexturePainting_0.50.297_EN.zip) | [日本語版 ZIP](https://github.com/Knshinkoi/KK-TexturePainting/releases/download/v0.50.297/KK_TexturePainting_0.50.297_JA.zip) |
| Koikatsu Sunshine (KKS) | [English ZIP](https://github.com/Knshinkoi/KK-TexturePainting/releases/download/v0.50.297/KKS_TexturePainting_0.50.297_EN.zip) | [日本語版 ZIP](https://github.com/Knshinkoi/KK-TexturePainting/releases/download/v0.50.297/KKS_TexturePainting_0.50.297_JA.zip) |

**日本語版の導入方法**　ゲームとCharaStudioを終了し、使うゲームの日本語版ZIPを `Koikatu.exe` または `KoikatsuSunshine.exe` と同じフォルダーに展開してください。更新時はDLLを2つとも上書きします。英語版と日本語版は同時に使えません。キャラメイクまたはCharaStudioで **左Ctrl＋左Shift＋F10** を押すと開きます。

[What's new / 更新内容（0.50.297）](https://github.com/Knshinkoi/KK-TexturePainting/releases/tag/v0.50.297)

1. Close the game and CharaStudio. Use BepInEx, the API for your game (KKAPI or KKSAPI), and the corresponding ExtensibleSaveFormat from BepisPlugins. Install Material Editor for your game to keep finished textures on a character card, outfit or Studio item.
2. Extract the ZIP for your game into the folder containing `Koikatu.exe` (KK) or `KoikatsuSunshine.exe` (KKS). When updating, replace both DLLs together.
3. Check that your game’s plugin (`KK_TexturePainting.dll` or `KKS_TexturePainting.dll`) and `TexturePaintingGpu.dll` sit together in `BepInEx/plugins/TexturePainting/`. If you previously used the full Clothing Fit plugin, back up and disable its DLL before starting the standalone painter. The two plugins register the same character data controller.

## Paint your first garment

1. Load a character in Maker, or select a character in the Studio scene tree. To paint a Studio prop, select that item in the tree instead.
2. Open the painter. Under **Projects**, enter a name and choose **Create project**. You can also select an existing project to preview its textures and choose which ones to open.
3. In **Work → Painting targets**, pick the garment, mesh and material slot. For a jacket design, start with **Main texture → Paint color**. Hovering over a mesh or material in the list highlights it on the model.
4. In **Layers**, choose an editable layer or press **Add**. Turn editing on, choose **Paint (Q)**, pick a color and drag on the jacket or the 2D texture. Hold **Left Alt** to move the game camera. **Ctrl + Z** undoes a stroke.
5. Choose **Save project** to keep your layers. For automatic saves, tick **Autosave** beside it and choose **2**, **5**, or **10 minutes**. Each project remembers its setting. To wear the painted jacket after closing the project, send its texture to **Material Editor**, then save the character card, outfit or Studio scene.

## What's new in 0.50.297 for KK and KKS

**KKS update · Raw 3D preview colors (0.50.297).** If you already downloaded KKS 0.50.297, including the earlier brightness fix, download your language again and replace both DLLs. **View raw texture on 3D** now shows the texture without the tint from screen effects. This changes only the preview. On displacement shaders, the KKS preview still follows the original mesh. Both KK downloads are unchanged.

**KKS版の3Dプレビューの色を修正しました（0.50.297）。** 前回の明るさ修正版を含め、すでにKKS版をお使いの方は使用言語のZIPを再ダウンロードし、DLLを2つとも上書きしてください。「元のテクスチャを3D表示」で画面効果による色の変化を抑えました。画像自体は変わりません。変位シェーダーを使う場合、KKSのプレビューは引き続き変形前のメッシュに沿って表示されます。KK版に変更はありません。

- **Find an option** takes you straight to a setting. Try typing `tablet` or `hard edge`. If a stroke is blocked, pause over the spot to see why.
- **Path (Z)** keeps several paths in one project. You can trace a collar, start a separate cuff design and come back to either path later.
- **Falloff** controls how your brush fades toward the edge. **Stroke stabilizer** smooths shaky mouse or pen strokes in 2D and 3D.
- **Create starting template** lets you start an empty texture with a color, transparency and size of your choice. Save a preset to reuse it.
- **View raw texture on 3D** keeps colors consistent when you hide Maker's controls in both games. In KK, it also follows raised and recessed areas on supported displacement shaders.

**Before sending a body alpha mask**, back up any mask you want to keep. In 0.50.297, **Send to Material Editor** saves that mask through Overlay Mods and replaces the outfit's existing body mask. Without Overlay Mods, the painter skips the mask and tells you. You can still export it as a PNG.

## Water runs

- With **Paint across multiple meshes** on, Water runs uses the visible checked meshes that support the chosen normal map. The 2D view can stay on any of them. A face or pixel selection limits where the water appears.
- In 0.50.297, if a checked garment only has the other normal map, the preview lists the affected pieces. Choose **Proceed** to use their available maps or **Cancel** to leave everything unchanged.
- With multi-mesh painting off, visible pieces of one garment that share the same material and normal map receive water together. For pieces with separate materials, check them together in multi-mesh mode.
- **Amount** is divided by surface area, with at least one starting point per included surface. Each distinct normal map gets one layer. **Also draw red on the Detail mask** follows the water even when the mask has a different resolution.
- **Update preview**, **Discard** and **Keep as layer** apply to the whole set. After keeping it, one **Undo** removes the water and its gloss together.

## Wet and other bake effects

- **Wet** and **Water runs** use multiple CPU cores for faster previews at full resolution. Each has a **Reset values** button. If a preview is open, press **Update preview** to apply the reset.
- **Wet** starts at full height, 8% edge softness, 100% darker hem and 33% strength. It follows visible edges, darkens the existing texture at 120% saturation with no tint and uses Normal blending. Cloth clings within 1 mm and fades out by 35 mm. **Show skin through** starts at 10% using real transparency on compatible main textures. Other materials use the skin color from the body.
- **Water runs** starts on **Detail normal map** with 350 runs, 9 cm length, 5 mm width, 32% wiggle, 215% drop size and 80% depth. Adding red to the Detail mask is off by default.
- **Project body normals** now recognizes garments with two copies of the same surface facing opposite ways. It uses the side facing out from the body for the projection. Unrelated pieces sharing texture space still have overlap protection.

## Painting across multiple meshes

- **Image file → Project across checked garments → Selection only** now clips the live preview to the selected areas on each checked texture. If you select just a jacket pocket and drag an image over the skirt too, only the pocket shows the image. Turn **Selection only** off to project across both garments again. An unselected texture with a full layer stack no longer blocks placement.

- **Paint only inside the selected area** now protects every checked mesh outside the selection. If you select a patch on a jacket, a stroke crossing the skirt only changes that patch. Select parts of both pieces to paint both. **Clear all selections** restores unrestricted painting. You can also turn off the area limit to keep the selection for later. Face and UV island selections still apply.
- With **Link layer creation, deletion and settings** on, changing the blend mode, opacity, saturation, brightness, contrast or hue also updates the matching linked layers on the other checked textures. It works even when the layers are in different positions. Only the setting you change is copied. **Reset** resets color adjustments together, keeping opacity and blend mode. One **Undo** reverses the whole change.
- To adjust just one texture, switch off linking. Turning it back on leaves existing differences in place until you change a setting. Meshes that use the same texture still share its pixels and layers.

## Make a repeating border

1. In **Layers → Bake effects → Pattern border**, choose **Draw pattern** beside **From selection**. To start from an existing design, select its tile and choose **Edit pattern**.
2. Name the repeat and pick a canvas size up to 2048 × 1024. Draw, warp or add text. **Wrap horizontally** continues a stroke across the left and right edges. Use **Centre seam** to work on the join in the middle.
3. Use **Load image** for a PNG or JPEG up to 4096 × 4096. Drag to move it, pull the handles to resize, or enter exact dimensions. Clear **Keep proportions** to change width and height independently. You can also rotate, flip, centre and change opacity. Click **Place image** to apply. **Adjust image** lets you reopen that placement until the next canvas edit.
4. Choose **Inside**, **Centred** or **Outside** for the border placement. Show the template above or below the art, or hide it. Check the repeat along a straight edge, a curve or a corner. The guide and preview background stay out of the PNG.
5. **Save pattern and use** saves one transparent repeat in your border patterns folder and selects it. If the name is taken, the editor adds a number. **Use without saving** selects a temporary pattern for this session.

Drag the lower-right corner of the window to enlarge the canvas. The artwork keeps its proportions and the saved image size stays the same. Once the repeat fills the available width, the live preview below grows to use the remaining room. Turn on **Enable explanations** in the main window and hover over a control for help.

Hover over the canvas and **scroll up or down** to change the brush size by 12 pixels per step, between 1 and 512 pixels. Use the **Size** slider for finer adjustments. The faint copies show how the brush wraps or mirrors. Scrolling outside the canvas moves the panel. **Shift + wheel** also resizes the brush over the controls.

Open **Draw → Brush shape → Choose brush** to switch between the round brush, built-in designs, your most recent session brush and saved PNG brushes. Click a thumbnail to use it here. **Paint tools brush** restores the brush you started with. Your main brush, pattern and Undo history stay intact. Use **Refresh** after adding a new PNG to the painting brushes folder.

Use **Flip ↔** or **Flip ↕**, turn the stamp by 90° in either direction, or use **Rotation** for a precise angle. **Reset** clears both flips and the angle. These controls affect the next stamp and leave existing artwork and the original brush unchanged.

Click once to place the previewed stamp. The editor ignores small movements during a click. Drag horizontally or vertically to stretch one dimension, or diagonally to change both. Pen and Eraser hold a steady strength throughout a continuous stroke. Lift and start a new stroke to build up the effect.

To remove a custom pattern, select it in **Pattern border**, choose **Delete pattern** and confirm. To recover a saved pattern, move its file from **Deleted patterns** back into the border patterns folder and click **Refresh**. Deleting a temporary pattern discards the unsaved copy. Built-in patterns are protected.

## Drawing tools

**Paint** and **Eraser** share **Strokes** (Freehand, Line, Curve, Spray), **Shapes** (Rectangle, Ellipse, Brush shape) and **Fills** (Bucket). Switching between Paint and Eraser keeps the chosen tool. Bucket follows connected areas of similar color on the visible texture and changes the active layer. Double-tap **Q** to return to **Freehand** with the round brush. Use the GPU engine and install both DLLs together for the drawing tools.

For rectangles and ellipses, choose **Outline** to follow the edge with your brush or **Filled** to cover the shape. **Rectangle → Filled** replaces Drag fill. The former Stretch option now has its own **Shapes → Brush shape** button. Drag from the centre to size a single brush impression, or hold Shift to keep its original proportions. With **Wrap around surface** enabled, Brush shape follows fabric connected within the stamp, so a nearby flap across an opening can stay clear. Resize the stamp to see the coverage update live.

In 0.50.297, **Pen pressure → Settings** lets you choose **Size**, **Opacity** and **Flow** independently. By default, lighter pressure makes lines and outlines thinner and spray dots smaller. Enable **Opacity** to vary the strength of filled shapes and stretched brushes with pressure. For smoother freehand or spray strokes, try **Stroke behavior → Stroke stabilizer** at 45%.

### Painting inside a garment

Under **Stroke behavior**, choose **Outer only** for the visible fabric, **Both sides** for the old two-sided behavior or **Lining only** to work underneath. Aim at the outside in 3D and start on a lined part. Enable **Preview lining under brush** to see the inner texture through the fabric. The preview stays out of your exported textures.

Paint and Eraser share the choice for freehand strokes, spray, lines, curves, rectangles, ellipses and brush shapes. 3D path strokes also use it. For image projection, **Lining only** uses the visible fabric as a guide. Bucket and the 2D view work directly on texture pixels.

If the lining is a separate mesh, check both meshes. Start at **3 mm** and increase the distance only if needed. If no lining is detected within that distance, the plugin shows **Garment has no lining**, switches to **Outer only** and keeps editing on. A stroke started in **Lining only** is never replayed on the exterior. On a partly lined garment, unlined spots are skipped. Where both sides share texture pixels, separate artwork needs separate UVs.

In the 2D view, **Paint limit** sits to the right of **Show UVs**. It works even when the UV lines are hidden and leaves 3D painting unchanged.

- **Inside UV** confines strokes and fills to the active UV islands, including checked meshes sharing this texture. Existing selections and **Pad texture edges** settings still apply.
- **Outside UV** paints between islands. It protects edge pixels used for texture filtering, including pixels sampled by UVs that extend past the image and either repeat or use the nearest edge. It also protects other known meshes sharing this image and leaves the linked overtex1 texture untouched.
- **everywhere** is the default. It lets you paint across the whole image within your current selection.

### Drawing on a texture or model

- Drag on the 3D model or the 2D texture for a live preview. Choose **Outline** or **Filled** for closed shapes. Hold Shift to draw a circle or square.
- Use **Line** for straight strokes. Select **Spray** to scatter brush marks while holding the mouse button down. Choose another stroke to stop spraying.
- For a **Curve**, release the endpoints, drag the pink handle, then choose **Apply curve** or **Cancel**.
- **Bucket** fills connected pixels of a similar color. Increase **Tolerance** to include more shades. **Fill padding** adds 0–8 pixels at the color boundary after the fill. Start with 1 pixel for small gaps and try 2 for a softer outline. Set it to 0 to protect thin lines. Use strokes for normal maps and inverted masks.
- On the model, enable **Wrap around surface** to follow folds and matched seams between checked meshes. Line, Curve, Rectangle and Ellipse follow steep folds and continue a little way around curved sides so the stroke can taper off. A wrapped shape at the waist now stays clear of a raised sleeve beyond the shape’s edge. Rotate the model to draw on the opposite side. Separate parts like buttons can stay unpainted. Turn wrapping off to project shapes from the current view. The 2D view edits the displayed texture directly.
- A completed shape or fill uses one Undo step, including when it crosses multiple textures.

## What you can do

- **Edit skin artwork as layers.** Choose **Layers → New layer from → Overlay & Underlay** to bring in the character’s skin artwork. On the body or face Main texture, the underlay sits beneath the overlay, with existing paint above both. Each imported layer starts locked. To save a separate overlay image, leave just the desired layers visible and choose **Export PNG → Layers only**.
- **Paint a custom shader texture.** Use the silver arrow beside the texture tabs and enter the slot name from Material Editor, such as `HeightTex`. Paint or bake Noise into RGB or an individual channel. With several materials checked, painting uses the same slot name on each eligible material. **Select by color → Match colors from** can read this map while you paint another texture. Open custom maps before moving a UV island so its artwork moves with the compatible maps.
- **Paint and retouch.** Use a brush for individual strokes or **Rectangle → Filled** to fill a rectangle with sharp or soft edges. **Clone** copies a detail from another spot. Its **Heal** option blends the copied fabric detail into the surrounding color. Use **Lining only** to paint inside a garment or **Both sides** to reach both surfaces.
- **Work with layers and selections.** Import an image as a decal, transform or tile a pattern inside a selection, or repeat it along a path on the model. **Image file → Project across checked garments** puts one image on the model like a slide projector: each checked garment takes its part inside its own UVs, as a new layer, and one Undo removes them all. While you place an image or transform a layer, **Guide grid** draws lines of a chosen size and color over 2D view and the model to help you line things up; it does not change the result. Layer masks let you hide and restore artwork. **Clip to layer below** is useful for keeping shading inside a logo.
- **Paint several pieces together.** Enable **Paint across multiple meshes** and check the pieces you want. A 3D stroke can cross the checked pieces. The 2D canvas shows one texture at a time. Use the arrows above the layer list to switch between their stacks. Pieces that share a texture also share its layers.
- **Project body normals onto clothing.** Select the garment and material in **Painting targets**, then open **Layers → Bake effects → Project body normals**. Choose the body map and the receiving garment map independently. Preview the result, adjust how far the projection reaches beneath the fabric, then choose **Keep as layer**.
- **Add surface detail.** In **Layers → Bake effects**, turn a selection or painted shape into raised or recessed detail on a normal map, add grain with **Noise**, lay an even square, hexagon, triangle or brick **Grid** over the fabric (it follows its sliders live while previewing), or place a gradient between two points on the model. Preview the effect and keep it as a layer when it looks right.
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

Both English editions build from the same C# source. The build target selects the game assemblies and runtime integrations. The Direct3D 11 helper is shared.

**Prerequisites**

- A modded installation of the game you are building for, including Character Maker, CharaStudio, BepInEx with Harmony, KKAPI or KKSAPI, and that game's ExtensibleSaveFormat. The compiler reads the assemblies from your installation.
- The .NET Framework C# compiler at `%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe`.
- Visual Studio C++ Build Tools with the **Desktop development with C++** workload and x64 MSVC tools. Install a Windows SDK that includes `fxc.exe` and the x64 Direct3D 11 libraries.

From the repository root, run the command for your game in PowerShell. Substitute your installation folder.

```powershell
# Koikatu (default)
.\source\build.ps1 -GameRoot 'C:\Games\Koikatu'

# Koikatsu Sunshine
.\source\build.ps1 -Game KKS -GameRoot 'C:\Games\KoikatsuSunshine'
```

[The managed build](source/build.ps1) compiles against both Studio and Maker for the selected game. Run `.\native\build.ps1` once to build the shared GPU helper. [The native build](native/build.ps1) finds the installed MSVC toolset and Windows SDK, compiles the shaders and links the helper. Some shader variants take several minutes to compile.

If you already have the generated shader headers from a matching build, you can reuse them with `.\native\build.ps1 -VerifiedShaderCache 'C:\path\to\headers'`. The script checks the shader sources and cached headers against the repository's hash manifest before using them.

To try your build, close the game and Studio. Copy the two files for your game into its `BepInEx/plugins/TexturePainting/` folder.

| Game | Managed plugin | GPU helper |
| --- | --- | --- |
| KK | `build/KK_TexturePainting.dll` | `build/TexturePaintingGpu.dll` |
| KKS | `build/KKS/KKS_TexturePainting.dll` | `build/TexturePaintingGpu.dll` |

The extra `*.MakerCompileCheck.dll` verifies that the source compiles against Maker. Leave it in the build folder. To check the installation, open Maker, load a character and press **Left Ctrl + Left Shift + F10**.
