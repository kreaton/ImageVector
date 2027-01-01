# How Image Vector is built

This document is for developers. It describes the design, the components and every class. For what the app does and how to build it, see the [README](../README.md).

## Overview

```
┌────────────────────────── src/ImageVector (WPF) ────────────────────────┐
│ MainWindow ── CanvasView      ColorPicker, Dialogs, EmojiWindow,        │
│      │            │           IconPreviewWindow, AboutWindow            │
│      └── Editor ──┘           Program, App, Updater, BuildInfo          │
└─────────────┬───────────────────────────────────────────────────────────┘
              │ uses
┌─────────────▼──────────── src/ImageVector.Core (no WPF) ────────────────┐
│ Document, Shape     Geometry, TextLayout, ColorFont, Colors             │
│ Renderer, Raster    SvgFile, SvgImport                                  │
└─────────────────────────────────────────────────────────────────────────┘
```

| Project | Purpose | Depends on |
|---|---|---|
| `src/ImageVector.Core` | The drawing itself: model, geometry, text, rendering, files | SkiaSharp, HarfBuzz, Svg.Skia |
| `src/ImageVector` | The Windows app: windows, tools, selection, undo, updates | ImageVector.Core, WPF, Velopack |
| `src/ImageVector.Tests` | xUnit tests for both | ImageVector |

## Design decisions

**One kind of object.** Everything on the canvas is a `Shape`; its `Kind` says how to draw it. There are no subclasses, so copying, undo and saving work the same way for every kind. The price is that a shape has properties its kind doesn't use.

**A box and a rotation.** A shape has an unrotated box (`X`, `Y`, `Width`, `Height`), flips, and a rotation about the box's centre. Outlines are made in local coordinates, from (0,0) to (`Width`, `Height`), and `Geometry.Transform` maps them to the document. A line is a box with its diagonal; an arrow always points right in its box.

**One renderer.** The canvas, the PNG and ICO export, the icon preview and the emoji thumbnails all draw through `Renderer`, so what you see is what you export. `SvgFile` writes SVG from the same `Geometry.Pieces`.

**Order is the list.** `Document.Shapes` runs from the lowest object to the topmost. The layer list shows it reversed.

**Undo by copying.** Each undo step is a clone of the whole document, up to 200 of them. This is cheap because a clone shares its strings, including embedded pictures, with the original. So string and array values must be replaced, never changed in place.

**Our files are ordinary SVGs.** The drawing is plain SVG with text as outlines, and the editable document sits beside it as JSON in `<metadata>`. A hash of the drawing is stored too: if another program changed the drawing, the hash no longer matches and the file is imported from what it shows.

**Import keeps the look first.** `SvgImport` makes editable shapes only when it can reproduce the drawing. Otherwise it keeps the whole file as one scalable graphic. Gradients are the exception: they become one colour, and the app says so.

**Drawings can't use the network.** `Renderer` turns off all external links in the SVG library. The update check is the app's only network traffic.

## ImageVector.Core

| Class | File | Responsibility |
|---|---|---|
| `ShapeKind` | `Model.cs` | The kinds of object: rectangle, ellipse, line, triangle, polygon, star, heart, arrow, path, text, image, SVG graphic |
| `Shape` | `Model.cs` | One object: position, colours, outline, and the settings of its kind. `DisplayName` is its layer name; `SameAs` compares everything that is saved |
| `Document` | `Model.cs` | Canvas size, background (one colour, or a linear or radial gradient) and shapes. JSON in and out, `Clone`, `SameAs`, and `NameNew`, which hands out "Rectangle 1", "Rectangle 2" and so on |
| `Geometry` | `Geometry.cs` | Outlines, transforms, bounds, hit testing, combining shapes (union, subtract, intersect, exclude), and giving a shape a new outline (`Reshape`) |
| `PathNodes` | `PathNodes.cs` | A path as points and handles: find, bend, add, remove, round |
| `Piece` | `TextLayout.cs` | One filled area of a shape: a path with an optional colour of its own, or a picture |
| `TextLayout` | `TextLayout.cs` | Turns text into outlines at a reference size of 100, with font fallback for emoji and other scripts. Results are cached |
| `ColorFont` | `ColorFont.cs` | Reads the colour layers of emoji fonts so that emoji become vectors (internal) |
| `Colors` | `Colors.cs` | Parses and formats `#RRGGBB` and `#RRGGBBAA` |
| `Renderer` | `Renderer.cs` | Draws a document or a shape on a Skia canvas. Decodes and caches embedded pictures and SVGs |
| `Raster` | `Raster.cs` | PNG and multi-size ICO export, and image import (for an icon, its largest picture) |
| `SvgFile` | `SvgFile.cs` | Writes our SVG files, and reads any SVG: our own losslessly, others through `SvgImport` |
| `SvgImport` | `SvgImport.cs` | Converts other programs' SVGs to editable shapes, or to one graphic |

## Image Vector (the app)

| Class | File | Responsibility |
|---|---|---|
| `Program` | `Program.cs` | Entry point. Runs Velopack's install hooks first, then the app, then installs a waiting update |
| `App` | `App.xaml(.cs)` | Loads the theme, opens the main window, shows unexpected errors |
| (styles) | `Theme.xaml` | The look of the controls in every window: colours, buttons, fields, lists, sliders and tabs. The title bar's own styles are in `MainWindow.xaml` |
| `MainWindow` | `MainWindow.xaml(.cs)` | Title bar with menu and tools, tool panel, property panel, file commands, clipboard and keyboard shortcuts |
| `MainWindow` | `MainWindow.Layers.cs` | The layer list: selecting, renaming, moving by button or by dragging, and the right-click menu |
| `Editor` | `Editor.cs` | The open document, the selection, undo and redo, unsaved changes, and the editing commands: order, align, group, combine, resize the canvas |
| `Tool` | `CanvasView.cs` | The tools in the tool panel |
| `CanvasView` | `CanvasView.cs` | The drawing surface: zoom and pan, drawing new shapes, the pen, editing points, moving, resizing, rotating, snapping |
| `ColorPicker` | `ColorPicker.cs` | A colour button with a palette, sliders and hex |
| `ScreenColorPicker` | `ScreenColorPicker.cs` | The eyedropper: covers all monitors with a still picture of the screen and returns the colour that was clicked |
| `GradientDirection` | `GradientDirection.cs` | The named directions of a gradient, for shapes and the background, with a sample of each. A drawing stores only the angle and whether it is radial |
| `Dialogs` | `Dialogs.cs` | Asks for a size (new drawing, canvas, PNG export) or for icon sizes |
| `EmojiWindow` | `EmojiWindow.cs` | The emoji picker; stays open so you can insert several |
| `IconPreviewWindow` | `IconPreviewWindow.cs` | The drawing at every icon size, on light and dark, following your changes |
| `AboutWindow` | `AboutWindow.xaml(.cs)` | Version, credits, and "Check for updates" |
| `BuildInfo` | `BuildInfo.cs` | Version, commit and build time, stamped in by `Directory.Build.props` |
| `Updater` | `Updater.cs` | The only place that checks for, downloads and installs updates. `MainWindow` shows a bar when one is ready |

## How things flow

**An edit.** A command calls `Editor.Apply`, which stores an undo step, makes the change and raises `Changed`. `MainWindow` then redraws the canvas and refreshes the layer list and title; an open icon preview redraws too. `Changed` also turns the undo and redo buttons on or off, from `Editor.CanUndo` and `CanRedo`. A new selection raises `SelectionChanged`, which rebuilds the property panel.

**The property panel.** `BuildProperties` adds one row per setting. `Row` names each field after its label, so that screen readers can say it. Settings that would do nothing, such as the thickness of an outline that isn't there, are hidden by `ShowUseful`. It only hides the rows and doesn't rebuild them, because picking a colour can make one useful while the colour drop-down is still open.

**A drag.** `CanvasView` changes the shapes directly while the mouse moves, starting from copies taken when the button went down. The undo step is stored at the first real change, so a plain click neither adds an undo step nor clears redo. `Changed` is raised once, when the button is released.

**Editing points.** `PathNodes` is made from the shape's outline whenever it is needed and never kept, so undo and the property panel can't get out of step with it. A change goes back through `Geometry.Reshape`, which fits the box around the new outline; a line becomes a path.

**Drawing.** `CanvasView.OnRender` → `Renderer.Draw` → `Geometry.Pieces` → Skia. The grid, guides, selection and handles are drawn on top by `CanvasView`.

**Opening an SVG.** `SvgFile.Read` checks for our metadata and its hash. If they match, it loads the JSON; if not, `SvgImport.Import` reads the drawing. `Document.GradientsFlattened` and `Document.LinksBlocked` tell the app what the import left out, so it can tell the user.

## Adding a new shape

1. Add it to `ShapeKind`, before `Path`, and any settings it needs to `Shape`.
2. Give it an outline in `Geometry.Outline`. Drawing, export, hit testing and combining then work.
3. Add it to `Tool`, and map the tool to the kind in `CanvasView.OnMouseDown`. If it isn't drawn by dragging out a box, handle it in `UpdateCreate`.
4. Add its button in `MainWindow.BuildTools`, its settings in `BuildProperties`, and a key in `OnKey` if it gets one.
5. If a setting is a length in pixels, scale it in `Editor.Scale`.
6. Update the README's feature and shortcut lists.

Kinds are saved by name, so never rename one. Older versions of the app can't open the editable drawing if it contains a kind they don't know.

## Tests

| Class | Covers |
|---|---|
| `SvgImportTests` | Imported and saved SVGs look like the original, hidden objects stay hidden, linked pictures are reported, and no SVG contacts a server |
| `EditorTests` | Undo and redo around clicks and drags and when they are offered, unsaved changes, and text with broken characters |
| `PathNodesTests` | Points and handles: nothing moves that wasn't dragged, also in turned and flipped shapes; bending, adding, removing and rounding, with undo |
| `BackgroundTests` | A graded background looks the same in PNG, ICO and SVG, is saved, copied and undone, older files open unchanged, directions get the right name, and shapes' gradients go the same way |

The import tests compare pictures: they draw the imported shapes and the original SVG and count the pixels that differ.
