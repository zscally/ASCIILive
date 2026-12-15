# ASCIILive

Turns your whole Windows desktop into ASCII in real time, on the graphics card, while you keep using it.

![A desktop drawn in small letters, with the text still readable](docs/preview.png)

## The live overlay (`ascii-overlay/`)

- Covers the whole screen or an area you pick. Clicks and typing pass straight through.
- Up to 1280 × 360 characters on a 2560 × 1440 screen. **Text clarity** keeps small text readable.
- Five character styles, four colour modes, see-through, and a clear spot that follows the mouse.
- Runs at the monitor's refresh rate (measured at 144 Hz on an RTX 5070, under 0.5 ms of graphics time per frame).
- **Snip to chat:** drag a box around anything and get art sized for Discord, WhatsApp, Telegram and more.
- **Pictures:** open, drop or paste one, then copy it as chat art or save it as a full-size ASCII image.
- **ASCII screenshots:** one shortcut copies what the overlay shows and saves it in Pictures, in the `ASCII overlay` folder.

| Shortcut | What it does |
|---|---|
| Ctrl+Shift+F7 | Open or close the window for screen sharing |
| Ctrl+Shift+F8 | Freeze on one frame, or carry on |
| Ctrl+Shift+F9 | Live ASCII on or off |
| Ctrl+Shift+F10 | Snip to chat |
| Ctrl+Shift+F11 | Show or hide the controls |
| Ctrl+Shift+F12 | Take an ASCII screenshot |

### Build and run

Needs Windows 10 version 2004 or newer, the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) and the WebView2 runtime (included with Windows 11).

```powershell
cd ascii-overlay
dotnet build -c Release -o app
.\app\AsciiOverlay.exe
```

The overlay hides itself from screen capture, because otherwise it would keep converting its own picture. It won't appear in the Windows Snipping Tool, OBS or screen sharing. Instead:

- **Screen sharing (Discord, Zoom, Teams, OBS):** press Ctrl+Shift+F7 to open a normal window that shows the live ASCII picture, then share that window rather than your whole screen. It can sit behind other windows, but not minimised. If it is in front on the same monitor, the overlay converts it too and you see a picture within a picture.
- **Snipping:** Ctrl+Shift+F12 takes an ASCII screenshot, or Ctrl+Shift+F8 freezes one frame that screen capture can see.

## The web page (`ascii-art-generator.html`)

Open it in any browser to turn a picture or words into art sized for a chat app. Nothing is uploaded.
