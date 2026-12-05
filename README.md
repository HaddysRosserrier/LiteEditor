# LiteEditor

A lightweight photo editor for Windows, written in C# and WPF. Place photos on a canvas, arrange, crop and cut them out, add text and speech boxes, draw and fill with colour (also on mask layers that leave everything underneath untouched), save your work to continue later, and export without losing quality.

## Run it

Needs the .NET 9 SDK on 64-bit Windows 10 or 11.

```
dotnet run --project src/LiteEditor
dotnet test
```

To build a copy to use or share (the other computer needs the .NET Desktop Runtime 9 or newer):

```
dotnet publish src/LiteEditor -c Release -o publish
```

## Installer

```
dotnet build installer -c Release
```

This publishes the app and packs it into `installer/bin/x64/Release/LiteEditor-Setup.msi` (about 5 MB). The WiX Toolset comes from NuGet during the build, so nothing else needs to be installed.

The installer puts LiteEditor in Program Files (Windows asks for permission), adds it to the Start menu and the desktop, makes `.lite` files open in LiteEditor with its icon, and lists it under "Open with" for photos without changing what opens them by default. It stops with a download link if the .NET Desktop Runtime 9 or newer is missing; LiteEditor also runs on later versions of .NET. Installing a newer version replaces the old one, and it can be removed in Settings > Apps.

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
| Add text, a box or a speech box | T, B or S. Style it in the side panel |
| Edit the text of a box | Double-click it, or select it and press Enter. Esc returns to the canvas |
| Point a speech box at something | Drag the orange dot |
| Draw | P for the pen, then draw. Shift draws a straight line, E switches between drawing and erasing whole lines. Enter, Esc or P puts the pen away, and everything drawn becomes one drawing to move, resize or rotate. Select a drawing before pressing P to add to it |
| Draw without touching anything else | M adds a mask layer over the whole canvas and picks up the pen. While the mask is selected under Layers, the pen and the fill bucket work only on it, and the bucket fills similar colours of what is underneath onto the mask. Clicks on the canvas go through it to what is below |
| Compare with and without a layer | Click its eye under Layers, or select it and press H. Switching on and off is one undo step at most. Hidden layers are not exported but stay in the saved canvas |
| Select a layer | Click it on the canvas, or in the list under Layers. Mask layers can only be selected in the list |
| Fill with colour | F for the fill bucket, then click: the background, a box, a pen line, a shape closed in by pen lines, or an area of similar colour in a photo. Enter or Esc puts it away. With a mask layer selected, it fills on the mask instead |
| Copy, cut, paste | Ctrl+C, Ctrl+X, Ctrl+V. Works between canvases and with other programs |
| Move | Drag (Shift keeps it straight), or the arrow keys |
| Resize | Drag a corner, or type a size. Boxes can also be dragged by their sides, and Shift on a corner scales a box together with its text |
| Line photos up | They snap to canvas edges and centre, to each other, and to guides. Hold Ctrl to place them freely |
| Add a guide | Drag from the top or left ruler. Drag it back onto the ruler to remove it |
| Show or hide rulers and guides | Ctrl+R |
| Rotate | Drag the blue dot (Shift for 15° steps), type an angle, or R / Shift+R for 90° |
| Crop | C, then drag the frame. Enter applies, Esc cancels. Press C again later to change it |
| Cut out by colour | W for the magic wand, then click a colour. Shift-click adds, Alt-click takes away, Delete removes what is selected. Enter or Esc closes the wand |
| Change which photo is on top | Ctrl+] and Ctrl+[ |
| Delete what is selected | Delete |
| Undo, redo | Ctrl+Z, Ctrl+Y |
| Zoom, pan | Mouse wheel; drag with the middle button or while holding Space |
| Fit in window, actual size | Ctrl+0, Ctrl+1 |
| Switch canvas, close canvas | Ctrl+Tab, Ctrl+W |
| Export as an image | Ctrl+E |

## Formats

Opens JPEG, PNG, WebP, TIFF, BMP, GIF (first frame) and ICO. HEIC and AVIF also open if Windows has the codec installed.

Exports PNG, WebP, TIFF and BMP without loss, and JPEG at up to quality 100 with full colour resolution.

## Saved canvases

A `.lite` file is an ordinary ZIP with the layout (`canvas.json`) and the photos. Photos opened from JPEG, PNG, WebP, BMP, GIF or ICO files are stored as the original file, byte for byte; everything else is stored as lossless PNG. The file does not depend on the photos staying where they were.

Because originals are stored unchanged, a `.lite` file also contains their camera metadata, which can include the location. Exported images do not.

The same goes for parts of a photo that were cropped, cut away or painted over, and for hidden layers: they are hidden, not deleted, so anyone who opens the `.lite` file can bring them back. Exported images contain only what is visible.

Canvases that use cropping or the magic wand are saved as version 2 of the format, canvases with text or boxes as version 3, canvases with drawings or paint as version 4, and canvases with mask layers or hidden layers as version 5. Copies of LiteEditor from before those features cannot open them.

Fonts are stored by name only. On a computer without the font, Windows substitutes another one.

Templates are separate: they are kept in `%APPDATA%\LiteEditor\sizes.json`.

## How quality is kept

- Edits only change where a photo is placed. Its pixels are never modified, so rotating or resizing repeatedly does no damage. A crop, cut-out or paint from the fill bucket is kept beside the photo and applied when drawing.
- Every export is rendered from the original pixels. A photo at its original size, at any multiple of 90°, comes out identical in the lossless formats. Other angles and sizes are resampled once.
- Text, boxes and pen lines are drawn as vectors at the size of the export, so they are always sharp. Shapes filled with the bucket have their edge hidden under the lines around them.
- "Full photo detail" enlarges the exported image so that photos shrunk to fit the canvas keep their resolution, up to 120 megapixels.
- JPEG is written with 4:4:4 colour. WPF's own encoder blurs colour even at quality 100, which is why the project uses SkiaSharp.

Current limits: images are processed as 8-bit sRGB, so 16-bit and wide-gamut photos are converted when opened. Camera metadata (EXIF) is not copied to exported files. Undo history is not saved with a canvas.

## Code layout

| Folder | Contents |
| --- | --- |
| `src/LiteEditor/Models` | Canvases, photos, boxes, drawings and mask layers, the fill bucket, undo, snapping, templates. States are immutable, so undo is a list of earlier states |
| `src/LiteEditor/Imaging` | Loading, rendering, export, saved canvases, clipboard, masks, magic wand, finding closed shapes and areas to fill on a mask layer |
| `src/LiteEditor/Controls` | `EditorSurface` draws the canvas and handles the mouse; `Rulers` draws the rulers; `CropTool`, `WandTool`, `PenTool` and `BucketTool` take over the mouse while they are open; `LayersPanel` lists the layers |
| `src/LiteEditor` | Main window, export window, theme; `Assets` holds the icon |
| `installer` | The Windows installer (WiX) |
| `tests/LiteEditor.Tests` | Pixel-exact quality tests, save and reopen tests, editing, crop, wand, text box, pen, bucket and mask layer tests |
