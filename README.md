# KK Texture Painting

A standalone texture painter for Koikatu Character Maker and CharaStudio. Paint characters and Studio items in 3D or in the 2D texture view, work with layers, and open painting projects created with Clothing Fit 0.50.72.

## Install

This KK English build is **0.50.156**. Saved body and face textures can open automatically when the mesh fits and the character's full name matches, even if the project or the loaded character has no card fingerprint. Different card fingerprints or a mismatch in names when a fingerprint is missing still require confirmation. If several versions fit the same texture slot, Projects asks which one to open.

0.50.155 (By Claude): While the Rainbow brush is on, a small **speed slider** appears under the rainbow button, at the right of the color wheel: top is fast (around the wheel in 2 seconds, 4×), bottom is slow (32 seconds, 0.25×), and the middle is the normal 1× (8 seconds). The speed stays steady; only the direction changes. Your speed is remembered between sessions.

0.50.154 (By Claude): **Rainbow brush**: a rainbow button at the top right of the brush color picker (also in the double middle-click picker). While it is on (white outline), the brush color glides around the color wheel at a steady speed and changes direction at random moments, so strokes come out in rainbow colors. Saturation and Brightness stay as you set them, and it keeps running after Done until you click it again. Offered for full-color painting (Main texture, Skin overlay, Hair gloss); the brush swatch shows a small rainbow while it runs.

0.50.153 (By Claude): The folder tip in Projects keeps its outlined box but uses the plugin's normal background and outline colors instead of green.

0.50.152 (By Claude): In **Projects**, a selected saved project lists its edits in groups: **Character** (body, face, hair), **Clothes**, **Accessories** and **Item**, one compact row per garment, sorted by slot (clothing slot such as Bottom or Legwear, accessory "Slot 16"). Each group has its own checkbox and a short summary (worn, not worn, to check). Not-worn and left-out garments are dimmed. Point at a texture's small picture to see a 240 px preview. Projects saved from this version on store 240 px previews (about 230 KB per texture); older saves keep their small ones until that texture is saved again.

0.50.151 (By Claude): In **Projects**, double-click a folder to open it, like in Windows Explorer (one click still selects it; the ▸ button still opens it). A teal note above the folders always explains that you drag projects onto a folder to move them, and inside a folder, onto **Up** to move them out.

0.50.150 (By Claude): Pointing at a mesh lights it **blue** on the model and pointing at a material slot lights it **lavender**, both in Work (Mesh and Material lists) and in the Painting targets list, matching the blue mesh list and the lavender material list. In Painting targets, mesh rows are now light blue and material names lavender. Garment tiles, Body, Hair and Accessories rows still light green; the layer stack light stays orange.

0.50.149 (By Claude): The protected bottom layer and the **New layer from** button are now called **Base texture** (was "Original texture", which could sound like an image from your computer). Projects saved before show the same layer as Base texture. The light that briefly appears and fades on the model when you point at the layer stack header or switch stacks is now orange, like the selected layer; pointing at a mesh or a list row stays green.

0.50.148: Drag paint and Drag selection now check which parts of the box are behind the UI once per gesture. This speeds up dragging across a clothed character when Maker or detached windows are open. Holes in controls that let the pointer through still let you paint.

With **Also paint the lining** on, Drag paint skips detailed checks for faces where no opposite-facing fabric is within the chosen distance.

Choose **Paint tools → Paint → Drag paint**, beside **Round brush**. Set your color or target transparency, stroke opacity and softness, then drag and release to paint. At 0% softness the edge is sharp. Higher values feather inward across the rectangle. Each drag takes one Undo, including when it spans several checked meshes. For the inside of a jacket, turn on **Also paint the lining** and set the maximum distance. This applies when painting on the model.

In multimesh editing, check both pieces if the shell and lining are separate meshes. The lining receives the outer surface’s edge softness. Open **Painting engine** to see which engine handled the last 3D box. Large 3D boxes can use the GPU for visible coverage. The CPU checks the lining distance and writes the paint to your editable layer.

In **0.50.146**, **Select (S) → Brush → Drag selection** gained Direct3D 11 support for finding visible texture pixels across active or checked meshes. 2D rectangles and small boxes on simple geometry use a faster CPU shortcut. Open **Painting engine** to see how the last box was processed or turn on **Use GPU even for simple boxes**. With 3D mirroring enabled, the CPU also matches the reflected surface.

In 2D the box selects the displayed texture. Drag to replace the current pixel selection, hold **Ctrl** to add, or **Shift** to remove. You can fill, clear, save or undo the result like a painted brush selection.

0.50.144 (By Claude): Fixed a bug where unchecking the garment shown in 2D (for example a swimsuit) put its texture on another checked garment shown through "Pad every mesh using this texture" (for example a coat), which then could not be checked again.

0.50.143 (By Claude): **Save and export** has no duplicate actions: the **Save project**, **Export PNG** and **Material Editor** tiles are the buttons, and the cards below hold their settings (the tiles show the chosen options; Save project lights up while there are unsaved changes; without a texture in 2D, the Export and Material Editor cards keep their own buttons). Material Editor lists one row per texture, for example "Coat · Main texture · 3 meshes". **Send UV changes to character** and **Send normal changes to character** are only in Save and export > Character mesh edits, with their SENT tags; the UV editor and the Normals tool show a short note pointing there.

0.50.142 (By Claude): It fixes the 0.50.141 cards and columns, which stayed at their narrow minimum width so labels wrapped: they now share the panel width. Buttons in the cards are rounded with line icons, Vertices / Islands turn pink when chosen, flips turn purple while on, Copy texture lights amber while moves wait for a copy, and the X / Y / W / H labels line up with their fields.

0.50.141 (By Claude, built on Codex's 0.50.140): New look for the UV editor options and the Place image / Transform layer panel, and an amber **SENT** tag beside **Send UV changes to character** and **Send normal changes to character**:

- **UV editor options:** three cards in working order: **1 · Select** (Vertices / Islands, counts, Show only selected island, the overlap button), **2 · Edit** (Undo / Redo, the quarter turns with the Rotate tool, Spread collapsed UVs) and **3 · Fix the image** (Copy texture to moved UVs and Make room for selected island, marked with an amber picture because they change the texture too). The Make room review uses the full width below the cards, and Send UV changes to character is the last step at the bottom.
- **Place image / Transform layer:** two columns. The left card shapes the image (Position, Size % with a labeled **Both** slider, Angle, flips). The right column has **Result** (Tile, Crop to mesh UVs, Only inside the selection / Crop to selection) and **View only** (Preview on model, See-through). Place (or Apply), Reset and Cancel run across the bottom and show their Enter / Backspace keys.
- **SENT tag:** after a send it stays until the project is reopened, closed or another project is opened. Any later change of that kind, Undo and Redo included, turns it into **SENT · edited since** until you send again.

Built on 0.50.140: in multimesh editing, Smear can pull color across a joined edge with Wrap around surface off. With the GPU engine selected, Direct3D 11 finds the receiving surface, looks up the source texels and blends the paint. Large or unsupported dabs can use CPU surface lookup. **Painting engine → Last 3D stroke** shows which path ran.

1. Install BepInEx, KKAPI, and ExtensibleSaveFormat for Koikatu. Material Editor and overlay features use their respective mods.
2. Close the game and Studio. If you use the full Clothing Fit plugin, back it up and disable its DLL before enabling the standalone painter. Both editions register the same character data controller.
3. Extract the KK standalone release ZIP into the game folder. You should see `KK_TexturePainting.dll` and `TexturePaintingGpu.dll` together in `BepInEx/plugins/TexturePainting/`.
4. Load a character in Maker, or select a character or a single item in Studio. Press **Left Ctrl + Left Shift + F10** to open the painter. If you previously customized the Clothing Fit shortcut, use that shortcut after migration.

In **Projects**, choose **Search…** to find a saved project by name. **All**, **Characters**, and **Items** filter the list independently. Character projects use a lavender person icon and Studio items use a teal cube.

## Changes in 0.50.140

UV layouts and painted vertex normals stay in the painting project by default. **Save project** keeps them for the next time you open it. To keep a layout or painted normals on the character after closing the project, choose **Send UV changes to character** or **Send normal changes to character**, then save the character card. Both buttons are under **Save and export → Character mesh edits**. The UV editor and Normals tool each have their own send button as well.

Each send captures the current edits of that kind for this project and outfit. If you keep editing and close the project, the character returns to the last version you sent, or to its existing mesh if you never sent changes. When a UV move also moved texture pixels, send the affected textures to Material Editor as well. In CharaStudio, save the scene after sending.

## Changes in 0.50.139

The UV editor turns on Show UVs when opened and restores your previous choice when closed. Vertices and Islands each show their own overlap button in the same spot. Make room for selected island reuses free space first. When extra space is needed, it adds a strip on the right, with room for the island’s edges, and keeps the height and existing texture detail.

Use 0.50.139 or newer to reopen a project saved with a custom-width canvas. Existing projects open normally.

## New in 0.50.138

On an expanded texture, painting over an older layer now carries the new color to the edge of the UV island in 3D. Existing projects also pick up the fix when reopened. A border painted directly in 2D on the same or a higher layer keeps its color.

## New in 0.50.137

**Make room for selected island…** and **Copy texture to moved UVs** now carry the paint color to the edge of the moved piece. This fixes the thin pale seam that could appear on a painted sleeve after moving it.

## New in 0.50.136

**Make room for selected island…** now recognizes garment pieces that use a repeated copy of the texture, including the overlapping coat pieces on Mitsuru's Battle Suit. In **UV editor → Islands**, click the piece and use **Next overlapping island** to choose the one you want. Click **Make room for selected island…**, review the destination and apply the move. Close the UV editor to paint that piece separately. Automatic placement requires each island to fit within a single repeat.

## New in 0.50.135

On a garment's primary UVs, choose **UV editor → Islands**. Use **Next overlapping island** to choose between stacked pieces, then **Make room for selected island…** to review the destination. The tool looks for unused space first and can add width up to the 4096-pixel limit. It copies the piece's appearance to a **Moved UVs** layer on each affected texture and keeps the original texel size. Close the UV editor to paint the pieces separately. One Undo restores the textures and UVs together.

Save the project to keep the editable result. To keep the change on the outfit, choose **Send UV changes to character**, send the affected textures to Material Editor, and save the card or coordinate.

## New in 0.50.134

The **Eyedropper (D)** picks the same texture color on the model as on the 2D canvas. In multimesh editing it samples the checked piece you click. You can still pick a displayed color from the background or an unrelated object. Choose **Screen color (with lighting)** to pick the shaded appearance of a painting target as well.

## New in 0.50.133

Choose **Select → Brush selection** and drag across checked meshes on the model. With the GPU painting engine enabled, the graphics card checks which texture pixels the brush can reach. Hold Shift at the start of a stroke to switch between adding and erasing. One Undo restores the selection across the checked textures.

## New in 0.50.132

With multiple targets checked, open Color mask and paint directly on the model. Each checked piece uses its own mask and pieces sharing a mask receive each dab once.

In Layers, open Bake effects and select Bake relief. With two or more painting targets checked, choose Checked meshes, then Current selection or Painted colors on layer. Choose Normal map or Detail normal map and preview. Update, keep, or discard the whole preview together. A shared destination gets one layer, and one Undo reverses the whole bake.

## New in 0.50.130 (By Claude)

- A new project starts with **Show guide on 3D** on and the guide placed **Under layers**. They take effect when Guide texture is turned on.

## New in 0.50.129 (By Claude)

- **2D mirror painting** (Left ↔ Right, Top ↕ Bottom, movable mirror lines, True mirror) works while several targets are checked. It mirrors 2D strokes on the texture shown in 2D only; checked meshes sharing that image show it too. Each texture keeps its own mirror settings. Strokes on the model still use the 3D mirror plane.

## New in 0.50.128 (By Claude)

- The green 2D badge in Painting targets marks the shown mesh for every texture, not only the Main texture.
- A checked mesh's Color mask or skin overlay shows its own layer header ("painted on this mesh only") instead of "This texture is not one of the checked meshes".
- A body checked by hand stays checked when the checklist reconnects (turning Paint across multiple meshes back on, closing the UV editor, Refresh meshes, outfit changes) while the same character stays loaded.

## New in 0.50.127 (By Claude)

- Fixed: with the body checked in Paint across multiple meshes, switching its texture in the 2D view (for example Main texture to Alpha mask) unchecked the body. Switching texture type now keeps every checked mesh.

## New in 0.50.126 (By Claude)

- **Image file** and **Transform** work while some checked meshes use other textures. The image or the transform goes on the texture shown in 2D; checked meshes that share it show it too, and the other checked targets are not touched. The hover text names them. The placed image is an ordinary layer on that texture, and one Undo removes it.

## New in 0.50.125 (By Claude)

- **Send to another texture** works while several targets are checked. It sends from the texture shown in 2D to another texture of the same material; checked meshes on that material show the layers too, and other checked targets are not touched. The hover text names them.
- One Undo reverses a whole send, in single-mesh and multi-mesh painting: after a Move, the layers come back to the first texture and leave the second in one step.

## New in 0.50.124 (By Claude)

- **Refresh texture** works while Paint across multiple meshes is on. It rereads the texture shown in the 2D view; checked meshes that use the same image update with it, and other checked targets are not touched. Its hover text names the texture and those meshes.

## New in 0.50.123 (By Claude)

- **Copy texture to moved UVs** can be undone. In the UV editor the first Ctrl+Z removes the copied texture from every texture it went to (main texture, masks, normal maps) and the island stays moved; the next Ctrl+Z undoes the move. Ctrl+Y redoes them. After closing the editor, Ctrl+Z removes the copy from all those textures together. The UV editor's history is no longer lost when the copy reopens the editor.

## New in 0.50.122 (By Claude)

- No more thin seam lines (for example on a coat's shoulders) while the UV editor is open during multi-mesh painting: the edge padding keeps treating the checked slots that share the texture as one garment while multi-mesh painting is paused.
- After each UV change the model keeps its last padded picture until the new one is ready, so it no longer flashes the plain texture.

## New in 0.50.121 (By Claude)

- **Open UV editor** also works while Paint across multiple meshes is on. Multi-mesh painting pauses while the editor is open (the checkbox says so) and turns back on, with your checklist, when you close it.
- **Copy texture to moved UVs** no longer leaves dark seams around the moved piece: the few pixels around it take the piece's own edge colours instead of what surrounded it at its old spot.
- Seams no longer come back on the model at certain steps (after a UV change, after leaving multi-mesh painting, before the first stroke): the model gets edge padding there too.

## New in 0.50.120 (By Claude)

- Fixed a thin seam line on the model after baking Shading, Edge highlights, Glow, Dust and similar effects (in any blend mode). Baked layers now stay inside the UV pieces, so edge padding fills the edges as it does for brush paint.

## New in 0.50.119 (By Claude)

- Painting across multiple meshes: two or more checked material slots now always paint together, also when they are slots of the same mesh. Before, slots of one mesh only took paint on the slot shown in 2D. With a single checked slot, painting still uses the single-mesh tools.

## New in 0.50.118 (By Claude)

- **Link layer creation and deletion** is on whenever you turn on Paint across multiple meshes (you can still turn it off).
- **Painting targets** is narrower and titled "Painting targets (Click to view)". Click a checked material's name to show it in 2D; a green **2D** badge marks the one shown. The View in 2D buttons are gone; names of unchecked or hidden slots can't be clicked.
- Each garment and each mesh has its own box: ✓ when all its slots are checked, – when some are, empty when none. Click it to check all its slots, or uncheck them all when they are all checked. Counts sit next to the names ("Coat 3/3").

## New in 0.50.117 (By Claude)

- The green light from the layer stack header lasts 0.5 seconds before it fades (it was 1 second).
- It also works from a detached Layers window while the main window is minimized.

## New in 0.50.116 (By Claude)

- Pointing at the layer stack header (the orange label) lights the material slots that use that texture in green on the model, like the Painting targets lists. The light lasts 1 second and fades out quickly; point at the label again to repeat it. Switching stacks with an arrow lights the new stack the same way. Hidden meshes don't light.

## New in 0.50.115 (By Claude)

- The layer stack header names as many meshes as fit (the "Layer stack, top first" text moved into its hover explanation) and shows the garment's icon on the right, the same icon as in Painting targets: one per garment, up to three. The second line names the garment. Single-mesh painting gets the same header.
- Every selection method has the same row in the same place: **Select all · Invert selection · Select none**. Brush selection and Select by color act on their shared selected area; Face selection and UV island selection act on their shared faces; the other kind is kept. **Clear all selections** is the only button that removes both, so the extra Select none / Clear selection / Clear selected area / Select no faces buttons are gone, also from Paint and the other tools. Select all is new for Brush selection and Select by color (the whole texture, to erase parts from).

## New in 0.50.114 (By Claude)

- When you paint several meshes, arrows beside **Layer stack, top first** switch between the checked meshes' layer stacks, one texture at a time (meshes that share a texture share a stack). The label names the meshes and shows which stack you are on. An arrow opens that texture in 2D, like choosing the mesh; each texture keeps its own active layer, and if the layer you were on is linked, its partner there is selected. The arrows wrap around and are dim with only one checked texture or in single-mesh painting.

## New in 0.50.113 (By Claude)

- **How to select** lights every method that holds a selection in Select area's green, with a ✓. The method you have open stays pink; if it also holds a selection, it gets a green bar along its bottom. Across meshes, a method lights when any checked mesh holds its kind of selection.
- **Invert selection** in every method. Brush selection and Select by color share one selected area, so both invert it; Face selection and UV island selection share the selected faces, so both invert those. Across meshes, Invert works on every checked mesh. One Undo.
- **Clear all selections**, a red button under the tool row in every tool, removes the selected area and the selected faces at once (on every checked mesh when painting across meshes). It is dim when there is nothing to clear. Saved selections and the path are kept. One Undo.
- Bake effects across meshes: while any checked mesh has a selection, checked meshes with nothing selected are left out (as Form shading already did).
- **Make a selection instead of a layer** keeps only the part inside the current selected area.

## New in 0.50.112

- Fixed a thin line across painted UV seams on multimesh garments such as Cross Halter. When several checked pieces share one texture, their edges are padded together whichever piece is shown in 2D. The 3D preview and padded export use the corrected edges.

## New in 0.50.111 (By Claude)

- **Place an image in multimesh painting** when every checked mesh uses the texture shown in 2D, for example a top and a bra on one material. The image becomes one layer on that texture, and one Undo removes it. **Transform** follows the same rule. If a checked mesh uses another texture, the button says how many and what to do.
- **Crop to mesh UVs** then keeps the UV islands of all those checked meshes, and **Only inside the selection** uses the faces selected on any of them. Every checked mesh on that texture shows the placement preview. In single-mesh painting the crop still uses only the current mesh.

## New in 0.50.110 (By Claude)

- On a layer mask, **Paint hides** the layer and the **Eraser brings it back** (it was the other way round, so a new mask seemed to do nothing). This is the same on an inverted mask.
- The mask thumbnail in the layer row shows the mask itself: white shows the layer, black hides it.
- While you paint a mask, the active layer card shows the layer's own colour swatch.

## New in 0.50.109 (By Claude)

Install both DLLs together: the GPU helper is updated.

- **Layer masks.** In the active layer card, choose **Add mask**. Hide parts of a layer by painting its mask, and paint again to bring them back; nothing is erased. Click the mask thumbnail in the layer row, or **Paint on: Mask**, to paint it: Paint hides the layer, the Eraser brings it back (0.50.110), and brush opacity sets how much. The mask tools are **Show mask on model** (a red tint over the hidden parts, never saved or exported; GPU painting engine), **Turn off**, **Invert**, **From selection**, **Apply to layer** and **Delete mask**. With **Link layer creation and deletion** on, linked layers get their masks together.
- **Clip to layer below.** A clipped layer only shows where the layer below it has paint, for example shading kept inside a printed logo. Clipped layers are indented with a blue mark, and the layer they clip to is labelled **clipping base**.
- **F / V** select the layer above / below. The layer's name shows at the bottom of the screen. In multimesh painting with linking on, they step through linked layers that have a match on another checked mesh.
- A **Linked #** label disappears once every other layer of its group is gone from the project, and comes back if Undo restores one.
- Projects that use a mask or clipping need 0.50.109 or later. Masks count toward the 16 layers of a texture.

## New in 0.50.108

- **View raw texture on 3D** now follows all three guide placement buttons. With **Under layers**, painted areas stay visible even at 100% raw opacity and 100% guide strength. Use **On top** to trace over a reference or **Underneath** to see it through the open texture. The guide is display-only.

## New in 0.50.107

- **Show guide on 3D** follows **On top**, **Underneath**, and **Under layers** on the shaded model. Choose **Under layers** to see your painted strokes over the guide. When **View raw texture on 3D** is visible, the guide stays on top of the raw preview.
- After removing the last painted texture on a material, you can switch to **Whole project** and remove the remaining painted textures, including those on unequipped items. Save the project to keep the removals.

## New in 0.50.106

- Fixed patches of the shaded garment flashing through **View raw texture on 3D** as the camera moved or zoomed.
- **Show guide on 3D** and **View raw texture on 3D** can now be enabled together. **Raw texture opacity** blends the open texture with the garment, then **Guide strength** controls how much of the reference appears over that result. The 2D placement buttons apply to the canvas. Painting, Clone, the eyedropper and PNG export use the artwork beneath the guide.

## New in 0.50.105

- In **Work → Texture and 2D view**, expand **2D view** and turn on **View raw texture on 3D** below **Guide texture**. For example, open **Detail mask** to see its red, green and blue areas on the model as you paint. In multimesh painting each checked material displays its own texture.
- **Raw texture opacity** controls the mix. At 0% you see the usual shaded garment, at 50% you see both, and at 100% you see the raw texture colors. Your brush opacity, saved textures and exports are independent of this slider. Editing and **Preview while editing** must be on.
- When two see-through materials overlap, the inspected surface can appear in front of the other one in raw view.

## New in 0.50.104

- **Imported** identifies artwork placed from an image file or added from a saved layer file. **Baked** identifies artwork made with **Bake effects**. The badges follow the artwork through renaming, copying, and project save and reopen. Ordinary painted layers need no origin badge.
- Earlier versions did not save how a layer was created. When opening an older project, the painter leaves those origin badges blank. **Linked #** and **empty** still show group membership and paint content.

## New in 0.50.103

- Linked-layer deletion now has a short confirmation. Check **Don't show again**, then **Delete**, to skip it for this project. Each new project shows the warning on its first linked deletion. **Undo** still restores the group in one step.

## New in 0.50.102

- In multimesh editing, turn on **Layers → Link layer creation and deletion**, then press **Add**. Each checked texture of the current type gets a new active layer with the same **Linked #** badge. Meshes that share a texture use one layer. The checkbox starts off.
- Hover over the badge with **Enable explanations** on to see where the group is used. With linking on, **Delete** removes the linked layers on checked textures. One **Undo** restores the deletion. With linking off, **Delete** affects the current texture only.
- Group numbers survive renaming, reordering, and reopening the project. Projects saved with linked layers require 0.50.102 or later. Use **Add** to create a group. Copies, imports, and baked layers are independent.

## New in 0.50.101

- **Clone from a baked layer.** Select the finished Ombre or other effect layer, choose **Clone → Active layer only**, and Ctrl-click the source. You can select a different layer for the stroke. Empty areas in the source layer leave gaps in the stamp.
- **Track the Clone source in 2D.** The blue marker follows its texture position as you pan and zoom, including under the brush and canvas guides.
- **Control how Heal mixes with the destination.** Enable **Heal** under **Clone → Stroke behavior** to reveal **Heal blend** and **Destination color match**. Try **Normal** at 100% to match surrounding fabric, or lower the slider to retain more of the source color. These settings apply to new strokes.

## New in 0.50.100

- **Move imported normal maps with a live preview.** Drag the image in the 2D view and watch the detail move on the model. Large placements use a quicker preview during movement and refine at the final position. **Place on new layer** uses the full texture resolution.
- **Clone transparent decals across meshes.** With **Respect source transparency** on, Ctrl-click a decal and paint it onto another checked mesh. The destination fabric shows around the copied design, even when the fabric beneath the source is a different color.

## New in 0.50.99

- **Save selections with a project.** In **Select → Saved selections**, name the selection and choose **Save selection**, then save the project. Reopen the project and choose the matching painting target to recall it. This also works for selections spanning checked meshes. Projects containing saved selections require 0.50.99 or later. Projects saved without them keep the previous format.
- **Heal with Clone.** On **Main texture → Paint color**, select **Clone** and turn on **Heal** under **Stroke behavior**. Ctrl-click clean fabric to set the source, then paint over a mark. Heal copies the fine detail and matches the color around the brush. For a logo, use a brush wide enough to reach clean fabric just beyond its edge.
- **Place an ombre on the model.** In **Bake effects → Ombre**, choose **Two points on model**. Pick the start and end on the garment, choose the two colors, then preview the gradient.
- **Import a normal map as a layer.** Open **Normal map** or **Detail normal map**, then choose **Layers → New layer from → Image file…**. Review the detected format and green direction using the same controls as a normal-map brush, then place the image as an editable layer.

## New in 0.50.98

Text in the main window and the detached Paint tools and Layers windows is sharper when you shrink them with **Scale proportionally**. For full-size text in a smaller window, choose **Reset to 100%**, turn off **Scale proportionally**, and drag the corner.

## New in 0.50.97 (By Claude)

A new folder no longer opens when you create it. You stay in the current list, and the new folder flashes. To rename a folder, select it and choose **Rename…**. Its projects stay inside it.

## New in 0.50.96 (By Claude)

When you drag projects into a folder, a card follows the pointer. With several projects, it shows a stack and a count. The projects you picked up fade, every folder is outlined, and the folder under the pointer fills in. The card reads **Move 4 to** the folder name before you let go, and the folder flashes when the move is done. Press **Backspace** or right-click to cancel the drag.

## New in 0.50.95

- Under **Paint tools → Paint → Stroke behavior**, **Also paint the lining** works with **Main texture → Paint color** as well as transparency and alpha masks. The maximum distance slider starts at 3 mm and goes up to 50 mm. For a separate lining mesh or material slot, check both pieces of the garment.
- Opening or creating a project starts the selection outline at **1 px** and its display tint at **4%**. Adjust either under **Selection display**.
- **Fill selected area** works with the multimesh checklist and supports grouped Undo across selected textures.

## New in 0.50.94 (By Claude)

The Noise and Bake relief options use the same button style as the other bake effects. **Also paint the lining** is now a switch under **Stroke behavior**, beside Straight lines and Spray. Its distance slider appears when it is on.

## New in 0.50.93

On **Main texture**, press **W** once for the Eraser. Press **W** twice quickly to switch between **Paint color** and **Paint transparency** with the Paint tool. A third quick **W** switches back. After a pause, use another double tap to switch again.

## New in 0.50.92

- Open the texture you want to edit and choose **Layers → Bake effects → Noise**. With **Checked meshes**, the same texture type receives grain on the checked materials. Choose **Shown in 2D** to affect only the current material.
- For colored speckles on a color texture, choose **Colored grain** and click **Grain color**. **Light and dark grain** varies the existing colors. Transparency and normal maps have their own grain controls.
- Turn on **Enable explanations** to read hover help in Noise and Bake relief. In Bake relief, **Match a painted color** chooses which part of the artwork to raise or recess.

## New in 0.50.91

- **Bake relief** opens the destination for you. On **Main texture** or another paintable texture, select the layer with your artwork. Choose **Layers → Bake effects → Bake relief → Painted colors on layer → All painted pixels**. Choose **Normal map** or **Detail normal map**, choose **Raise** or **Recess**, and click **Preview relief**. Look for the light catching the edge of the artwork. Use **Update preview** after adjusting strength or edge width. Choose **Keep as layer**, then **Save project**. **Current selection** also works on an empty source layer.
- **Noise** defaults to **Checked meshes** during multimesh editing. Each compatible checked material gets grain in its affected area. Checked meshes that share a texture get one layer between them. Choose **Shown in 2D** to work on just the current material. Color masks and skin overlays use that scope.
- Bake relief and Noise display progress, results and any reason a preview could not start below the preview controls.

## New in 0.50.90

- Under **Bake effects → Bake relief**, use a selection or the paint on your active layer to raise or recess a shape in the **Normal map** or **Detail normal map**. To isolate a painted color, pick it on the artwork and adjust tolerance. **Show affected area** previews the footprint on the model and in 2D.
- Under **Bake effects → Noise**, choose the area to receive grain. Use the mesh UVs, current selection, or the painted portion of the active layer. Adjust the grain size, strength and direction before keeping the preview as a layer.
- **New layer from → Selection on layer** copies selected artwork above the active layer.
- For a garment with thickness, enable **Also paint the lining** while painting transparency or an alpha mask in 3D. The default maximum separation is 3 mm. Check both pieces for a lining on a separate mesh or material slot in multimesh editing.
- In **Projects**, drag one or more projects into a folder or onto **Up**. Select folders using their checkboxes, open them with their arrows, and use **Delete** to review the options. Keeping the contents moves them up one level. Separately selected projects are deleted under either option.
- Texture-edit cards share a single background color. The outline identifies the current texture.

## New in 0.50.89

Crop a moved or tiled layer to a selection, or repeat its artwork along a 3D path. The 2D texture view now shows shortcuts for the active tool. In **Edit brush → Draw**, hold Left Shift and scroll to change brush size.

## New in 0.50.88

Project folders organize the browser while keeping project and export files at their existing paths. Sort by last save, project name or character name in either direction.

Both texture cleanup buttons follow the selected scope. Inactive layers are easier to distinguish, and the rename field highlights when you can type. The character-card toggle sits at the top of the Normals tool. Explanations work in detached panels, and the shortcut guide opens with the controls for your current tool.

## Fit a pattern inside a selection

Select the area on the texture or model. In **Layers**, choose the layer with your artwork and open **Transform…**. Turn on **Crop to selection**, then move the artwork or enable **Tile across the texture**. The selection stays in place as you position the pattern. To crop to the mesh's UV islands as well, enable both checkboxes.

**Apply** trims the transformed layer to the selected area. Other layers can still show through outside it. **Undo** brings back the entire previous layer.

## Repeat layer artwork along a path

Select a color layer with the motif you want to repeat. Choose **Layers → Change this layer → Repeat along path…**. With editing on, click points on the model and drag a segment's diamond to bend the path. In the Path controls, adjust the size and spacing. Enable **Turn brush along the path** to turn the copies around bends, or clear it to keep their orientation relative to the current view. Press **Repeat along path** to paint the copies onto a separate layer.

## Paint a Studio item

Select one item in the Studio workspace tree, open **Projects**, give the project a name and choose **Create project**. In **Work**, choose a mesh, material and texture. You can also check several meshes belonging to that item. Close the project to switch to a different item.

**Save project** keeps your editable layers. To show the finished texture when you reload the scene, send it to Material Editor on the item and save the Studio scene.

## Open an existing project

Open **Projects** and select the saved project. The default project folder is `UserData/clothing fit plugin/texture painting/`. The standalone painter reads the original format and imports existing folder preferences on first launch. Change project, export, and brush paths under **Projects → Folders**.

## Paint normals across expressions

Use **Normals (X)** on the face and finish the stroke. The edit follows mouth and eye expressions automatically, including expressions that only move vertices. Previously saved vertex-normal edits get the same treatment when loaded. Hold **Show original** to compare the shading in the current pose.

## Clone, hue and Lock transparency

**Clone (C)** paints with texture copied from another spot. Choose **Pick source…** and click the spot to copy, or Ctrl+click it directly, on the model or in the 2D view, then paint where it should go. On the model the source stays pinned to the fabric when the camera turns, and copying works across checked meshes and UV pieces. Choose **What you see** or **Active layer only**; **Aligned** makes the source follow each stroke. With the Direct3D 11 painting engine selected, Clone samples and paints on the GPU in the 2D view and on the model, including copies between checked meshes with different textures.

In the active layer card, **Hue** turns the layer's colors around the color wheel, and **Lock transparency** limits painting, smearing, blurring and filling to what is already painted on that layer. Texture edits that use either are saved in format 7, which Clothing Fit 0.50.72 cannot read.

## Build on Windows

The managed build uses the .NET Framework C# compiler and the game, BepInEx, KKAPI, and ExtensibleSaveFormat assemblies from your local Koikatu installation. The native GPU helper uses Visual Studio C++ Build Tools for x64 and the Windows SDK with `fxc.exe`.

```powershell
.\source\build.ps1 -GameRoot 'C:\Games\Koikatu'
.\native\build.ps1
```

Both scripts write to `build/`. Install `KK_TexturePainting.dll` and `TexturePaintingGpu.dll` together. The additional `KK_TexturePainting.MakerCompileCheck.dll` verifies compilation against Maker and is only a build check.
