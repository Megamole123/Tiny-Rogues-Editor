# Tiny Rogues Editor

A simple Windows program for changing the game data of [Tiny Rogues](https://store.steampowered.com/app/2088570/Tiny_Rogues/).
You can change enemies, bosses, weapons, equipment, class skills and more. Pick something from a list, type a new number, and save.
You don't need to know anything about Unity or modding.

> **Unofficial fan tool.** It isn't made by or affiliated with the developers of Tiny Rogues. Use it at your own risk, and only on your own copy of the game.

## What you can change

- **Enemies and bosses:** health, armor, speed, weaknesses, resistances, names, enrage phases, and touch damage
- **Boss and enemy attacks:** number of bullets, spread, speed, and delays, grouped by boss
- **Weapons:** damage range, attack speed, stat scaling, rarity, and damage type
- **Equipment, consumables, and traits**
- **Character classes:**
  - starting stats
  - starting weapon, starting equipment, and starting consumables
  - which **active skill** and **passive ability** a class has
- **Class active skills:** mana cost, cooldown, cast time, and damage
- **Weapon enchantments, companions, status effects, set bonuses, and permanent upgrades**
- **Mastery:** the highest mastery level (normally 30, from 1 to 500), the XP cost of each level (or all at once with a multiplier) and the paragon level cost. You get 1 perk point per mastery level.

Changed values are highlighted, and the original value is shown next to them. The most useful settings (health, damage, attack speed…) are in **bold**.

## Safety features

- **Automatic backup.** The first time you save, the editor copies the original game file to `Tiny Rogues_Data\Tiny Rogues Editor Backup`. **Restore Original Game Files** puts it back in one click.
- **Changes survive game updates.** Every saved change is also kept in a list in `%AppData%\TinyRoguesEditor\my-changes.json`. When Steam updates or repairs the game, the editor notices on its next start. It then offers to put your changes back and makes a fresh backup of the new game files. If an update removed something you had changed, the editor tells you which changes could not be applied.
- **Checks what you type.** Numbers are range-checked, yes/no settings use tick boxes, and lists use drop-downs, so you can't type a value the game can't read.
- **Undo** throws away anything you haven't saved yet.
- **Won't save while the game is running.** It asks you to close Tiny Rogues first.

## Download

Get the latest ZIP from the [Releases page](https://github.com/Megamole123/Tiny-Rogues-Editor/releases/latest), unzip it anywhere, and run **Tiny Rogues Editor.exe**. You don't need to install anything else. Windows 10/11 64-bit is required.

Windows may say "Windows protected your PC", because the program isn't digitally signed. Click **More info → Run anyway**.

### It's real and safe

Tiny Rogues Editor v1.0.0 was scanned on Hybrid Analysis by 26 antivirus engines, and **none of them flagged it** (threat score 0 / 100):

![Hybrid Analysis result for Tiny-Rogues-Editor-v1.0.0-windows.zip: 0/26 antivirus detections, threat score 0/100](docs/virus-scan-v1.0.0.png)

## Using it

1. Start **Tiny Rogues Editor.exe**. It finds a normal Steam install of the game by itself. Otherwise it asks you where the game is.
2. Pick a category on the left, then the thing you want to change. The search box helps you find it.
3. Click a value on the right and change it.
4. Close the game and press **Save Changes to Game**.
5. Start the game and try it out.

See [HOW TO USE.txt](HOW%20TO%20USE.txt) for more tips.

**Optional extras:** there's a dark mode (on by default). You can also put a picture named `background.png` next to the program to use it as the editor's background.

## Building from source

Requirements: Windows and the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0).

```
cd Source
dotnet publish -c Release -o ..\App
```

Then run `App\Tiny Rogues Editor.exe`.

To make the public release ZIP (a single self-contained `.exe` that starts with default settings):

```
powershell -ExecutionPolicy Bypass -File build-release.ps1
```

The ZIP is written to `publish\`. Settings, the list of saved changes and the game folder location are stored per user in `%AppData%\TinyRoguesEditor`, never next to the program, so a release never contains anyone's personal settings or edits.

## How it works

Tiny Rogues is a Unity game built with IL2CPP, and its asset files don't contain field layouts. The editor rebuilds them from the game's own `GameAssembly.dll` and `global-metadata.dat`:

- It uses [AssetsTools.NET](https://github.com/nesrak1/AssetsTools.NET) and its Cpp2IL add-on for this.
- LibCpp2IL supplies names for enum values and flags.

Almost all gameplay data lives in `resources.assets` as MonoBehaviours. The editor reads them, shows them as a table, and writes back only the objects you changed. Everything it can't safely edit stays untouched, byte for byte.

The mastery numbers aren't data. They're constants written into the game's code, so the editor finds them by decoding the mastery functions in `GameAssembly.dll` with [Iced](https://github.com/icsharpcode/Iced), changing only those numbers in place. It offers the mastery settings only if the code looks exactly as expected, so after a game update it either finds the right spots again or leaves the file alone. The game fills its list of levels with one "add" block per level, so to change how many levels there are, the editor replaces those blocks with a short loop that does the same "add" over a table of XP costs stored in the space they used. The new code is checked by decoding it again before anything is written.

A big game update can change how the data is laid out. If that happens, the editor may need updating too.

## License

The editor's code is released under the [GNU General Public License v3.0](LICENSE). This doesn't cover Tiny Rogues itself or any of its content.

## Credits

- [AssetsTools.NET](https://github.com/nesrak1/AssetsTools.NET) by nesrak1
- `classdata.tpk` from [UABEA](https://github.com/nesrak1/UABEA)
- Cpp2IL / LibCpp2IL by Samboy063
- [Iced](https://github.com/icsharpcode/Iced) x86 decoder
- Tiny Rogues is made by its developers, and all game content belongs to them. This repository contains no game files.
