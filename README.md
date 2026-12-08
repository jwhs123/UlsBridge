# UlsBridge: print from LightBurn straight to a Universal Laser Systems laser

UlsBridge lets you use **File > Print (keep colors)** in LightBurn and have the job arrive in the ULS Universal Control Panel (UCP) with real vector cut lines. No exporting to PDF or re-opening the file in another program.

It is a small Windows background program plus one extra printer queue. It does not modify LightBurn, the ULS driver or UCP.

![Before and after in the ULS control panel](images/0-before-after.png)

Left: a LightBurn job printed straight to the ULS driver. Right: a LightBurn job using all eight colours, printed through UlsBridge.

## Why printing from LightBurn doesn't work on its own

LightBurn can't drive a ULS controller, but it can print to any Windows printer, and a ULS laser is driven through a Windows printer driver. The print arrives in UCP, but the outlines come out as faint, broken raster lines instead of cut lines.

The cause is the type of pen LightBurn draws with:

- Windows has two kinds of pen: *cosmetic* (always one device pixel wide) and *geometric* (has a real width).
- The ULS driver treats a line as a vector only if it is drawn with a cosmetic pen. Anything drawn with a geometric pen is rasterised, even at width 0 or 1.
- LightBurn always prints with geometric pens. Setting its print line width to 0.001 or 0 does not change the pen type.

The same red square printed straight to the ULS driver with eight pen setups. The three broken ones use geometric pens; the fourth is an exact copy of what LightBurn sends:

![Pen type test](images/4-pen-type-test.png)

UlsBridge swaps the pen type between LightBurn and the driver. The drawing itself is not changed: same coordinates, same page.

## What you need

- Windows 10 or 11
- The ULS driver and UCP already installed, with your laser showing up as a printer
- LightBurn (any edition that has File > Print)
- Administrator rights once, for the install

## Install

1. Download [UlsBridge.zip](https://github.com/jwhs123/UlsBridge/releases/latest/download/UlsBridge.zip) and unzip it anywhere.
2. Double-click **Install.cmd** and accept the administrator prompt.
3. Wait for "Done."

The installer:

- finds your ULS printer (it asks if you have more than one)
- builds `UlsBridge.exe` from the included source file `UlsBridge.cs`, using the C# compiler that ships with Windows, and puts it in `C:\ProgramData\UlsBridge`
- adds a printer queue called **LightBurn to ULS** that uses the same ULS driver
- sets the converter to start at login for every user of the PC, and starts it

## Use

1. In LightBurn, put cut lines on layers set to **Line** and engraving on layers set to **Fill**.
2. Choose **File > Print (keep colors)**. Plain "Print" turns everything black.
3. Pick the **LightBurn to ULS** printer.
4. Print. The job appears in UCP a second or two later.

Power, speed, PPI and Mode come from the ULS settings for each colour, as with any other program. LightBurn's own cut settings are not used. Each job is sent with the current Printing Preferences of the laser's own queue, and you can adjust it in UCP afterwards as usual. The Preferences button in LightBurn's print dialog is ignored unless you set `settings=dialog` in `C:\ProgramData\UlsBridge\UlsBridge.ini`.

### Colours

The ULS driver has eight pens. LightBurn's first eight layers map onto them like this:

| LightBurn layer | LightBurn colour | ULS pen |
|---|---|---|
| 00 | black `000000` | Black |
| 01 | blue `0000FF` | Blue |
| 02 | red `FF0000` | Red |
| 03 | green `00E000` | Green (snapped to `00FF00`) |
| 04 | yellow `D0D000` | Yellow (snapped to `FFFF00`) |
| 05 | orange `FF8000` | Orange (snapped to `FF6600`) |
| 06 | cyan `00E0E0` | Cyan (snapped to `00FFFF`) |
| 07 | magenta `FF00FF` | Magenta |

![LightBurn's eight layer colours after conversion](images/5-eight-pens.png)

Four of LightBurn's colours are slightly off the exact ULS values, so UlsBridge moves near-miss line and fill colours onto the exact pen colour. Colours that are not close to any pen are left alone. Turn this off with `snap=0` in `C:\ProgramData\UlsBridge\UlsBridge.ini`.

**A colour only cuts if its pen Mode allows vectors** (Rast/Vect or Vect in the ULS settings, Manual Control). If a colour engraves when you expected it to cut, check that colour's Mode in the Printing Preferences of the laser's own queue.

### Manual Control and the Materials Database

The ULS driver has two modes, chosen by which tab is active in its Printing Preferences:

- **Materials Database** only understands black (engrave), red (cut) and blue (vector mark). Every other colour is turned into greyscale raster.
- **Manual Control** uses all eight colours, each with its own Mode, Power, Speed and PPI.

UlsBridge handles this for you. A job that uses only black, red and blue is sent in whatever mode the laser is set to. A job that uses any other colour is switched to Manual Control automatically, so its power and speed come from the Manual Control tab. Check those values in UCP before you press start.

To change this, set `manual=always` (every job uses Manual Control) or `manual=never` (never switch) in `C:\ProgramData\UlsBridge\UlsBridge.ini` and restart `UlsBridge.exe`.

## Tested with

- ULS PLS6.75, driver and UCP 5.39.62
- LightBurn 2.2.02
- Windows 11

Results were checked in UCP's job preview and by reading the print jobs before and after conversion: a LightBurn file using all eight colours came out with every outline as a vector line in the right pen colour, with identical coordinates. **It has not yet been run on the laser itself**, so do your first job on scrap.

Other VLS / PLS / ILS models use the same driver family and should behave the same, but are untested. The installer picks up any printer whose driver is from Universal Laser Systems.

## Troubleshooting

- **Nothing shows up in UCP.** Check that `UlsBridge.exe` is running (Task Manager > Details). It starts at login; to start it by hand, double-click `C:\ProgramData\UlsBridge\UlsBridge.exe`. Jobs printed while it was not running are waiting in the helper queue and go through as soon as it starts.
- **The "LightBurn to ULS" queue says Paused.** That is intentional. Do not resume it: its port goes nowhere, and a resumed job is thrown away.
- **A message box says a job could not be passed on.** The job stays in the helper queue. The log at `%LOCALAPPDATA%\UlsBridge\log.txt` has the reason.
- **Lines still raster.** Make sure you printed to "LightBurn to ULS", not directly to the laser's own queue, then check the colour's Mode as described above.
- **Several people share the PC.** Each logged-in user runs their own copy of the converter, and it only handles that user's jobs.

## Uninstall

Double-click **Uninstall.cmd**. It removes the converter, its autostart entry and the helper queue. Your ULS printer, driver and UCP are not touched.

## How it works

1. The helper queue uses the ULS driver but is paused and points at the `nul:` port, so jobs printed to it are spooled (as EMF) and go no further.
2. `UlsBridge.exe` polls that queue. For each finished job it reads the spooled EMF pages through the Windows spooler API.
3. In each page it rewrites every `EMR_EXTCREATEPEN` record that creates a solid geometric pen into a 1-pixel cosmetic pen, keeping the colour and dash style, and snaps near-miss pen and brush colours.
4. It opens the real ULS printer with that printer's current default settings (DEVMODE), plays the pages back at 1:1, and deletes the job from the helper queue.

The fix is not LightBurn-specific. Any program that draws thin lines with geometric pens (many Qt-based programs do) can print to the helper queue.

## Files

| File | Purpose |
|---|---|
| `Install.cmd` / `Install.ps1` | Installer |
| `Uninstall.cmd` / `Uninstall.ps1` | Uninstaller |
| `UlsBridge.cs` | Full source of the converter (one file, about 410 lines) |
| `LICENSE.txt` | MIT licence |

Not affiliated with LightBurn Software or Universal Laser Systems. Use at your own risk, and never leave a laser running unattended.
