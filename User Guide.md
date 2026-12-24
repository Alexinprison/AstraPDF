# AstraPDF 1.9.0 User Guide

[中文使用说明](使用说明.md) · [Download the latest release](https://github.com/Alexinprison/AstraPDF/releases/latest)

## Getting started

AstraPDF runs on **Windows 10 or 11, x64**, with .NET Framework 4.8 or later. You can read and edit PDFs offline.

1. Extract the entire ZIP and launch `AstraPDF.exe`. Keep the DLLs in the same folder as the application.
2. AstraPDF opens in English on first launch. Choose **简体中文** or **English** at the top of the window to switch languages. AstraPDF remembers your choice.
3. Press `Ctrl+O` to select one or more PDFs, or drag files onto the app icon or the reading window.

## Reading and navigation

**New PDFs open in Continuous view.** Scroll across pages with the wheel, touchpad or `J` / `K`. Switching between open tabs keeps each tab's layout and reading position.

Hover over **Read**, **Edit text** or **Review** for instructions. The **Read** tip follows the current layout. The tips and menus leave the document area at its full height.

The four icons to the left of the zoom controls are **Single page**, **Two pages**, **Continuous** and **Full-screen reading**. Hover over an icon to see its name. Green marks the current layout.

![The bottom bar with Continuous selected and the editable zoom percentage on the right](docs/reading-controls-en.png)

| Focus or layout | What `J` and `K` do |
| --- | --- |
| Thumbnails | Select the next or previous page. Type a number first to move several pages |
| Single page | Turn to the next or previous page |
| Two pages | Turn a spread at a time, for example from pages 1–2 to pages 3–4 |
| Continuous | Scroll down or up. Hold the key or use the wheel to cross page boundaries |

- **Two pages** pairs pages 1–2, 3–4 and so on. An unpaired last page appears centered. Click either page to select it. A green border marks the current page. The bottom navigation buttons and `Page Down` / `Page Up` turn spreads. The page field, editing tools and `dd` act on individual pages.
- Press `H` to select the current thumbnail and return to your last single-page or two-page layout. The first time, you get single-page view. Press `L` to resume continuous reading.
- Press `Ctrl+G` to select the page number, type a number and press `Enter`. Press `Esc` to cancel. In full screen, `Ctrl+G` brings the controls back.
- Type a page number followed by `g` or `G` to jump to it. For page 12, press `1`, `2`, then `G`. Press `Esc` to cancel a pending command. Press `gg` for the first page or `Shift+G` for the last.
- Press `Ctrl+F` to search, `Enter` or `F3` for the next match, and `Shift+F3` for the previous match. In the search, page-number and zoom fields, letters, digits and `Delete` edit the field.
- In **Read**, drag over text with the arrow pointer and press `Ctrl+C` to copy. **Edit text** and text markup tools use a text cursor. Pen, shape and note tools use a crosshair.

### Following links and returning to your place

In **Read**, move the pointer over a linked heading, footnote or cross-reference. A hand appears and the bottom bar previews the page number or web address. Click once to follow the link. Drag to select text. Links work on either page of a spread, in continuous reading and in full screen. In full screen, drag to pan.

Internal links and bookmarks keep your current zoom. Press `Alt+←` to go back or `Alt+→` to go forward. The back and forward buttons on your mouse work too. Each tab remembers jumps to page numbers, search results, links, bookmarks and reading marks. Ordinary scrolling and page turns leave this history alone.

For HTTP and HTTPS links, including web addresses recognized in the text, AstraPDF shows the address and asks before opening your browser. Links cannot launch programs, run scripts or open other files.

### Marking a place in the current tab

To check an answer and return to the question, press `m` then `a` at the question. After checking the answer, press the apostrophe key followed by `a` (`'a`). Choose any letter from `a` to `z`. Setting the same letter again moves that mark.

You can also open **Bookmarks** and click **Mark this spot**. Click a mark to jump to it or **×** to remove it. Marks follow pages when you move or insert pages. If you delete a marked page, undo the deletion to use the mark again.

Each tab has 26 temporary marks. Closing the tab clears them. They leave the PDF and its embedded bookmarks unchanged.

### Jumping to a bookmark

Click **Bookmarks**, the middle icon at the top of the left sidebar. Expand a chapter with the arrow and click a title to jump to its page. When the PDF specifies a location on the page, AstraPDF scrolls to it while keeping your layout and zoom. To return to a selected bookmark after scrolling away, click it again or press `Enter` with the bookmark focused.

![Mark a points to page 6 above the PDF's own bookmarks. Linear maps on page 11 is selected.](docs/bookmarks-en.png)

The number on the right follows the current page order. A dash (—) means there is no available page in this PDF. You can still expand a heading to reach its children. If you deleted the target page, undo the deletion with `u` to restore it. A PDF without embedded bookmarks shows an empty list with a message.

### Panning, zooming and full screen

| Action | Result |
| --- | --- |
| Hold the right mouse button and drag | Pan the view |
| Slide two fingers on a touchpad | Scroll vertically, horizontally or diagonally |
| `Shift` + wheel | Scroll horizontally. Zoom in first if the page already fits |
| `Ctrl` + wheel | Zoom around the pointer |
| `Ctrl` with `+` or `-` | Zoom in or out |
| Click the zoom percentage | Enter a whole number from 9 to 600, such as `125` or `125%`. Press `Enter` to apply or `Esc` to cancel |
| `Ctrl+1` | Zoom to 100% |
| `Ctrl+2` | Fit the width |
| `Ctrl+0` | Fit the whole page |
| `F11` | Enter or leave full screen. `Esc` also exits |

Full screen hides the title bar, tabs, tools, sidebar and scroll bars. During a comparison, only the selected document fills the screen. Drag with either mouse button, zoom with `+` or `-` and turn pages with the left and right arrows or `Page Up` / `Page Down`. Use `Space` to advance and `Shift+Space` to go back. Continuous reading still works with `L` and `J` / `K`.

## Working with multiple PDFs

Each PDF opens in a tab in the same Windows window and keeps its reading position, search, edits and undo history. Opening the same path again selects its tab. Tabs with identical filenames show their folders.

- Click a tab or use `Ctrl+Tab` / `Ctrl+Shift+Tab` to move to the next or previous document.
- Use **Documents** to compare two PDFs side by side. Click **End comparison** to return to one document.
- Press `Ctrl+W` or click the × on a tab to close it. The × on the window title bar closes all tabs and asks about each document with unsaved changes.

> In **Organize pages**, dropping several PDFs onto an open document merges them into it. Press `Ctrl+O` to open them separately.

## Editing existing text

Choose **Edit text**, click the text, enter a replacement and confirm. Clear the field to remove the text. AstraPDF edits one text object at a time, keeps its baseline and tries the original font first. When the font lacks a character, AstraPDF tries to embed a suitable system font.

Use **Fit longer text to the original width** to compress a longer replacement horizontally. You can annotate scans, outlined text and text inside reusable graphics with notes or ink. If AstraPDF cannot reliably identify the original text or an inline image boundary, it leaves the page intact and explains the issue.

## Reviewing

Click **Review** and choose a tool. The current tool appears at the top of **Comments**. Click its name to open the menu again. Each tab remembers the color and size of each tool. Changing these settings affects new annotations only.

![The Review menu with Pen selected. The sidebar has a color palette, a width slider and an eraser shortcut.](docs/review-en.png)

| Tool | How to use it |
| --- | --- |
| Pen `P` | Drag to draw or click to make a dot. Choose a color and adjust the stroke width in the sidebar. |
| Eraser `E` | Drag across ink to erase whole strokes. A single sweep can remove several strokes. Some PDFs group multiple strokes into one ink annotation, which is erased as a unit. |
| Highlight, Underline, Squiggly, Strikethrough | Drag across selectable text, including multiple lines. Use the pen or shapes for scans and outlined text. |
| Line, Arrow | Drag from the start to the end. Release at the arrowhead. |
| Rectangle, Ellipse | Drag between opposite corners to outline an area. |
| Note | Click to leave a comment. The page shows an icon and the sidebar displays the text. |
| Text box | Set the font size, click the page, then enter text to display directly on it. Supports Chinese, English and line breaks. |

The pen and eraser shortcuts work in **Review**. Press `Esc` during a drag to cancel. After releasing the mouse, press `u` or `Ctrl+Z` to undo and `Ctrl+Y` to redo. A single undo restores every stroke removed in one sweep.

Click a comment in the sidebar to locate it. Double-click to view or edit the text. Select a comment and click **Delete** or press `Delete` in the list to remove it. The eraser only acts on visible, unlocked ink. Text boxes created in AstraPDF remain editable. For text boxes from other readers you can view the text. Saving stores standard PDF annotations separately from the underlying page content. Review tools are unavailable when the PDF restricts annotations.

## Exporting a page as PNG

Choose **Export page as PNG…** from **Documents** or **Organize pages**, or press `Ctrl+Shift+E`. In two-page view, select the page to export first. Choose a file name ending in `.png`.

The image includes the current page's rotation, crop and visible annotations, including unsaved changes. Search indicators, temporary text selections and window controls stay out of the picture. Exporting leaves the PDF's save state unchanged. AstraPDF renders at 144 dpi and scales down oversized pages. Image export is unavailable when copying is restricted.

## Organizing pages

Hover over **Organize pages** to see the actions without changing mode. Click the tab to switch to thumbnails and drag pages, or pick an action from the menu. With **Review** or **Organize pages** focused, press `↓` to open the menu, the arrow keys to move, `Enter` to choose, and `Esc` to close.

Use these commands in the document or thumbnail list. Addresses refer to the current page numbering. At least one page must remain.

| Action | Result |
| --- | --- |
| `dd` | Delete the current page immediately |
| `d12` or `d+12`, then `Enter` | Delete page 12 |
| `d3-7`, then `Enter` | Delete pages 3 through 7 inclusive. Spaces are optional, as in `d 3 - 7` |
| `Backspace` / `Esc` | Correct or cancel a pending command |
| `u` or `Ctrl+Z` | Undo one operation. A single undo restores a deleted range and its annotations |
| `Ctrl+Y` | Redo |

In **Organize pages**, you can also perform the following operations.

- **Delete a selection.** Hold `Ctrl` and click noncontiguous thumbnails, then choose **Delete pages**.
- **Move or rotate pages.** Drag a thumbnail onto the upper or lower half of another thumbnail, or use **Move earlier**, **Move later** or **Move to**. **Rotate** turns the selection 90° clockwise.
- **Merge PDFs.** Insert the selected documents after the current page.
- **Split.** Enter `2,5` to create PDFs for pages 1–2, pages 3–5 and the remaining pages. You can also create a separate PDF for each page. AstraPDF uses the current edits and writes the results to a new folder under your chosen location. Click **Open output folder** to view them.

## Saving and recovery

`Ctrl+S` saves the active PDF. `Ctrl+Shift+S` saves a copy. Keep reading, searching or editing during a save. Each save records the revision at the time you started it. If you make further edits, press `Ctrl+S` again after the first save finishes.

AstraPDF asks before overwriting a file whose contents have changed on disk since you opened or last saved it. If a file was moved or removed, AstraPDF asks before recreating it at the original location. Choose **No** to return to your edits.

Undo and redo remain available after saving. AstraPDF keeps up to 31 undo steps. For larger files it trims the history to limit memory use while retaining the most recent operation. Closing the tab ends the document's undo history.

AstraPDF uses the [MIT License](LICENSE). The `licenses` folder in the portable package includes notices for PDFium, qpdf and their dependencies.
