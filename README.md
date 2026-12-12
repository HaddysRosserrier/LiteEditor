# LiteEditor

A lightweight photo editor for Windows, written in C# and WPF. Place photos on a canvas, arrange, crop and cut them out, add text and speech boxes, draw and fill with colour (also on mask layers that leave everything underneath untouched), save your work to continue later, and export without losing quality.

## Run it

Needs the .NET 11 SDK on 64-bit Windows 10 or 11. The app is built for .NET 9, 10 and 11, so `run` and `publish` need `-f` to choose one; `dotnet test` runs the tests on all three.

```
dotnet run --project src/LiteEditor -f net10.0-windows
dotnet test
```

To build a copy to use or share (the other computer needs the .NET Desktop Runtime of that version or newer; use `net9.0-windows` for .NET 9):

```
dotnet publish src/LiteEditor -c Release -f net10.0-windows -o publish
```

## Installer

```
powershell -File installer/build-installers.ps1
```

This builds three installers in `installer/bin/x64/Release/` (about 5 MB each): `LiteEditor-Setup-net11.msi`, `LiteEditor-Setup-net10.msi` and `LiteEditor-Setup-net9.msi`, for computers with .NET 11, 10 or 9. To build just one, use `dotnet build installer -c Release -p:DotNet=9` (or `11`; `10` is the default). The WiX Toolset comes from NuGet during the build, so nothing else needs to be installed.

The installer puts LiteEditor in Program Files (Windows asks for permission), adds it to the Start menu and the desktop, makes `.lite` files open in LiteEditor with its icon, and lists it under "Open with" for photos without changing what opens them by default. It stops with a download link if the .NET Desktop Runtime it was built for (9, 10 or 11, or newer) is missing; LiteEditor also runs on later versions of .NET. Installing a newer version replaces the old one (also when switching between the .NET 9, 10 and 11 installers), and it can be removed in Settings > Apps.

To release a new version, raise `<Version>` in `src/LiteEditor/LiteEditor.csproj`. The installer takes its version from there.

The icon is `src/LiteEditor/Assets/LiteEditor.svg`. `LiteEditor.ico` next to it was made from it, with sizes from 16 to 256 pixels; make it again if the drawing changes.

## Use it

| To do this | Do this |
| --- | --- |
| New canvas | The + after the last tab, or Ctrl+N. While no canvas is open, double-click anywhere |
| New canvas from a size or template | The small arrow next to the + |
| Save a template | The save button next to the size list stores the size, background and guides. Use the same name again to update a template. While a canvas matches a template, the button removes it |
| Apply a template to the current canvas | Choose it in the size list. Photos stay where they are |
| Open photos directly, each on its own canvas | Ctrl+O, or drop them outside the canvas |
| Save a canvas to continue later | Ctrl+S, or Ctrl+Shift+S for a new name. Reopen it with Ctrl+O or by dropping it on the window |
| Add photos to the current canvas | Ctrl+Shift+O, or drop them on the canvas |
| Add text, a box or a speech box | T, B or V. Style it in the side panel |
| Make text stand out (word art) | The arrow next to the text button adds text in a ready-made style: Comic, Outline, Shadow, Pop or Sunset arch. For any text, set "Text outline" (a line around the letters) and "Shadow" (how far it falls) in the side panel, each with its own colour. 0 means none |
| Bend text, or blend its colour | In the side panel, "Text shape" bends the letters into an arch, a wave or a bulge, or slants them so that they rise to the right, and "Bend (%)" says how much: from -100 to 100, where below 0 bends them the other way. "Gradient to" blends the letters from the text colour at the top to a second colour at the bottom |
| Choose a kind of speech bubble | The arrow next to the speech box button adds a speech box, speech oval, thought bubble (a cloud with a trail of circles), shout (a jagged burst), shout box (a rectangle with straight sides and three spikes bursting out of each corner) or whisper (a dashed outline). Or change the shape of any box in the side panel, where "Dashed line" and "Curved tail" work with every speech shape |
| Edit the text of a box | Double-click it, or select it and press Enter. Esc returns to the canvas |
| Point a speech box at something | Drag the orange dot |
| Draw | A for the pen, then draw. Shift draws a straight line. S erases whole lines instead, and A goes back to drawing. Enter, Esc, or the same key again puts the pen away, and everything drawn becomes one drawing to move, resize or rotate. Select a drawing before pressing A to add to it |
| Draw without touching anything else | M adds a mask layer over the whole canvas and picks up the pen. While the mask is selected under Layers, the pen and the fill bucket work only on it, and the bucket fills similar colours of what is underneath onto the mask. Clicks on the canvas go through it to what is below |
| Compare with and without a layer | Click its eye under Layers, or select it and press H. Switching on and off is one undo step at most. Hidden layers are not exported but stay in the saved canvas |
| Select a layer | Click it on the canvas, or in the list under Layers. Mask layers can only be selected in the list |
| Fill with colour | F for the fill bucket, then click: the background, a box, a pen line, a shape closed in by pen lines, or an area of similar colour in a photo. Enter or Esc puts it away. With a mask layer selected, it fills on the mask instead |
| Paint with a brush | D, then paint. Fade sets how softly the brush fades out towards its edge, from a sharp edge at 0% to fading all the way from the middle at 100%. Colour, opacity and size are in the side panel; [ and ] also change the size. Painting over the same spot within one stroke does not build up the paint |
| Smudge | Q, then drag to smear colours like a finger in wet paint. Size and strength are in the side panel; [ and ] also change the size |
| Spray | G, then hold the button down to spray specks of colour like a spray can: the longer you hold still, the thicker it gets. "Density" sets how thickly the specks come out, and "Fade" gathers more of them in the middle |
| Clone (copy one spot onto another) | W, Alt-click the spot to copy from, then paint where it should go. The copy follows the brush; Alt-click again for a new spot. Brush, spray, smudge and clone strokes go onto the selected mask layer, or a new one, so the photo itself never changes: hide the mask to compare, and the pen's eraser removes whole strokes. Enter or Esc puts the brush away |
| Choose a colour | Click a colour box in the side panel: pick any colour in the colour area and hue strip, a palette colour, or type a colour code |
| Switch between your own colours | Under the colour of the pen, bucket and brush, and in every colour box, are up to 10 colours of your own. Click one to use it, and "+" adds the current colour. If that colour is already there, "+" opens the colour box instead, and the colour you choose is added when it closes. To change one, choose the new colour, then right-click the one to change and pick "Replace with the current colour": it keeps its place and number key. To remove one, click the Ã— on its corner when the mouse is over it, or right-click it and pick "Remove". With the pen, bucket or brush, keys 1 to 9 and 0 pick them in order. They are kept for next time |
| Pick a colour from the canvas | The eyedropper next to the colour code, then click the canvas; Esc cancels. With the pen, bucket or brush, Alt-click or press I. It takes the colour as it will be exported, and keeps the opacity you had chosen |
| Copy, cut, paste | Ctrl+C, Ctrl+X, Ctrl+V. Works between canvases and with other programs |
| Move | Drag (Shift keeps it straight), or the arrow keys |
| Resize | Drag a corner, or type a size. Boxes can also be dragged by their sides, and Shift on a corner scales a box together with its text |
| Line photos up | They snap to canvas edges and centre, to each other, and to guides. Hold Ctrl to place them freely |
| Add a guide | Drag from the top or left ruler. Drag it back onto the ruler to remove it |
| Show or hide rulers and guides | Ctrl+R |
| Full screen | F11, or the button at the bottom right. F11 again goes back |
| Rotate | Drag the blue dot (Shift for 15Â° steps), type an angle, or R / Shift+R for 90Â° |
| Mirror | X mirrors left to right, Shift+X top to bottom, or use the two mirror buttons in the toolbar. A photo that fills the canvas takes everything drawn over it along. Text stays readable: a box mirrors its shape and where its tail points |
| Merge layers | Select a layer and press Merge under Layers (Ctrl+M) to flatten it into the one under it, for instance pen lines or smudges on a mask layer into the photo, so that they move, resize and turn together. Repeat to merge more. Text, boxes and lines in it can no longer be changed on their own afterwards, and Ctrl+Z takes it back |
| Crop | C, then drag the frame. Enter applies, Esc cancels. Press C again later to change it |
| Cut out by colour | E for the magic wand, then click a colour. Drag sideways while clicking to change the tolerance and watch the selection grow or shrink. Shift-click adds, Alt-click takes away, Delete removes what is selected. "Follow gradients" (on by default) also selects colours that change gradually, so one click takes a whole sky that fades from blue to pale; sharp edges still stop it. Colours are compared as the eye sees them. Enter or Esc closes the wand |
| Fix a selection by hand | With the wand open, D switches to the brush: paint to add to the selection, Alt-paint to take away, [ and ] change the size. Grow and Shrink move the edge of the selection by the number of pixels set above them, Invert (Ctrl+Shift+I) selects everything else. Ctrl+Z takes back strokes and steps one at a time |
| Change which layer is on top | Drag it up or down in the list under Layers: a blue line shows where it will go. Move the pointer off to the side before letting go to leave it where it was. Or select it and press Ctrl+] (forward) and Ctrl+[ (back) |
| Delete what is selected | Delete |
| Change the shortcut keys | See [Shortcut keys](#shortcut-keys) below |
| Undo, redo | Ctrl+Z, Ctrl+Y |
| Zoom, pan | Mouse wheel; drag with the middle button or while holding Space |
| Fit in window, actual size | Ctrl+0, Ctrl+1 |
| Switch canvas, close canvas | Ctrl+Tab, Ctrl+W |
| Export as an image | Ctrl+E |

## Shortcut keys

The tools sit under the left hand:

| Key | Does | Key | Does |
| --- | --- | --- | --- |
| A | Pen | Q | Smudge |
| S | Erase lines | W | Clone |
| D | Brush | E | Magic wand |
| F | Fill bucket | V | Speech box |
| T | Text box | B | Box |
| C | Crop | M | Mask layer |
| H | Hide or show a layer | R, Shift+R | Rotate 90Â° |
| X, Shift+X | Mirror left to right, top to bottom | Ctrl+M | Merge down |
| G | Spray | | |
| I | Pick a colour from the canvas (with the pen, bucket or brush) | 1 to 0 | Colours from your palette |

Pressing the key of the tool that is already open puts it away. To use other letters, create `shortcuts.json` in `%APPDATA%\LiteEditor` with the ones to change, for example:

```json
{ "Pen": "P", "Wand": "W" }
```

The names are Pen, Erase, Brush, Fill, Smudge, Clone, Wand, Crop, Text, Box, Speech, Mask, Hide, Rotate, PickColor, Mirror and Spray. A letter that another shortcut had is swapped with it, so no two share a key (above, Clone gets E). Restart LiteEditor to use the file. In the code, the default keys are all in one list at the top of `src/LiteEditor/Shortcuts.cs`, and every tooltip and hint follows them.

## Formats

Opens JPEG, PNG, WebP, TIFF, BMP, GIF (first frame) and ICO. HEIC and AVIF also open if Windows has the codec installed.

Exports PNG, WebP, TIFF and BMP without loss, and JPEG at up to quality 100 with full colour resolution.

## Saved canvases

A `.lite` file is an ordinary ZIP with the layout (`canvas.json`) and the photos. Photos opened from JPEG, PNG, WebP, BMP, GIF or ICO files are stored as the original file, byte for byte; everything else is stored as lossless PNG. The file does not depend on the photos staying where they were.

Because originals are stored unchanged, a `.lite` file also contains their camera metadata, which can include the location. Exported images do not.

The same goes for parts of a photo that were cropped, cut away or painted over, and for hidden layers: they are hidden, not deleted, so anyone who opens the `.lite` file can bring them back. Exported images contain only what is visible.

Canvases that use cropping or the magic wand are saved as version 2 of the format, canvases with text or boxes as version 3, canvases with drawings or paint as version 4, canvases with mask layers or hidden layers as version 5, canvases with brush, smudge or clone strokes as version 6, canvases with thought or shout bubbles, dashed outlines or curved tails as version 7, canvases with mirrored layers or outlined or shadowed text as version 8, and canvases with shout boxes or bent or gradient text as version 9. Copies of LiteEditor from before those features cannot open them.

Fonts are stored by name only. On a computer without the font, Windows substitutes another one.

Templates are separate: they are kept in `%APPDATA%\LiteEditor\sizes.json`.

## How quality is kept

- Edits only change where a photo is placed. Its pixels are never modified, so rotating or resizing repeatedly does no damage. A crop, cut-out or paint from the fill bucket is kept beside the photo and applied when drawing.
- Every export is rendered from the original pixels. A photo at its original size, at any multiple of 90Â°, comes out identical in the lossless formats. Other angles and sizes are resampled once.
- Brush, spray, smudge and clone strokes are kept as pixels on a mask layer, at canvas resolution (at most 16 megapixels for the whole canvas), and saved losslessly. "Full photo detail" does not add detail to them.
- Text, boxes and pen lines are drawn as vectors at the size of the export, so they are always sharp. Shapes filled with the bucket have their edge hidden under the lines around them.
- "Full photo detail" enlarges the exported image so that photos shrunk to fit the canvas keep their resolution, up to 120 megapixels.
- JPEG is written with 4:4:4 colour. WPF's own encoder blurs colour even at quality 100, which is why the project uses SkiaSharp.

Current limits: images are processed as 8-bit sRGB, so 16-bit and wide-gamut photos are converted when opened. Camera metadata (EXIF) is not copied to exported files. Undo history is not saved with a canvas.

## Code layout

| Folder | Contents |
| --- | --- |
| `src/LiteEditor/Models` | Canvases, photos, boxes, drawings and mask layers, the fill bucket, the colour palette, undo, snapping, templates. States are immutable, so undo is a list of earlier states |
| `src/LiteEditor/Imaging` | Loading, rendering, export, saved canvases, clipboard, masks, magic wand and refining its selection, finding closed shapes and areas to fill on a mask layer |
| `src/LiteEditor/Controls` | `EditorSurface` draws the canvas and handles the mouse; `Rulers` draws the rulers; `CropTool`, `WandTool`, `PenTool`, `BucketTool` and `BrushTool` (paint, spray, smudge and clone) take over the mouse while they are open; `LayersPanel` lists the layers and reorders them by dragging; `PaletteStrip` shows the user's own colours |
| `src/LiteEditor` | Main window, export window, theme; `Assets` holds the icon |
| `installer` | The Windows installer (WiX) |
| `tests/LiteEditor.Tests` | Pixel-exact quality tests, save and reopen tests, editing, crop, wand, text box, pen, bucket, mask layer, layer order, colour picker, palette, brush and shortcut key tests |
