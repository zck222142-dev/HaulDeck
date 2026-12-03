# HaulDeck

Control your truck in **Euro Truck Simulator 2** and **American Truck Simulator** from a stream deck, even when the game runs on a different PC than the deck. That PC can be a desktop, a laptop or a handheld.

**[Download HaulDeck](https://zck222142-dev.github.io/HaulDeck/)** · Free and open source (MIT)

> **Public beta.** Everything below works, but expect a few rough edges. Features marked *preview* are newer and less tested. If something goes wrong, please [open an issue](https://github.com/zck222142-dev/HaulDeck/issues).

## What it does

* **Deck keys light up** to show what the truck is actually doing: lights, parking brake, cruise, trailer attached and more.
* **Presses go straight into the game** through SCS's official input SDK. No faked key presses, and the game doesn't need to be the focused window. Engine, horns, suspension and the trailer brake work while you hold the key.
* **Two PCs, one network.** The game PC and the deck PC connect over your home network, Wi-Fi or wired. You choose which connection to use, or leave it on Automatic.
* **Layouts:** Essentials, Full Cockpit, Heavy Haul, or your own. HaulDeck puts them on your deck for you.
* **Presets:** build your own routines from taps, holds, waits and "only if" conditions. A preset can repeat until pressed again (like a siren made from both horns) or run on a dial (a cruise speed dial, for example).
* **Live map:** a map window on the deck PC that follows your truck, with your speed, the speed limit, your job and the GPS distance left. **Build full map** on the game PC reads every road and city from your own game files (including the map DLCs you own), and the roads you've driven are highlighted on top.
* **Music and PC sound:** play/pause, skip, PC volume and a volume dial for one app you choose on the deck PC (any app that plays sound, such as a browser or a music player).
* **Phone as a deck** *(preview)*: scan the QR code in **Settings → Phone as a deck** (same Wi-Fi) and your phone gets **Truck**, **Music** and **Presets** pages with big touch buttons. It can keep the phone screen on. Nothing to install on the phone.
* **One-press updates** from inside the app.

### Supported decks

| Deck | Status |
|---|---|
| Razer Stream Controller / Loupedeck (Loupedeck software 6.x) | Supported |
| Elgato Stream Deck (Stream Deck software 6.4+, incl. Stream Deck +) | Preview |
| Your phone (any modern browser) | Preview |

## Install

You need Windows 10 or 11 on both PCs, and ETS2 or ATS (Steam version, kept up to date).

1. Download **HaulDeck.exe** from the **[HaulDeck page](https://zck222142-dev.github.io/HaulDeck/)** and run it on **both** PCs. It installs itself, so there's no separate installer.
   * Windows may show "Windows protected your PC" because HaulDeck isn't code-signed. Click **More info → Run anyway**.
2. **Game PC:** choose **Host**, then ETS2 or ATS. HaulDeck installs the game plugin for you. The game asks once about "advanced SDK features" when it starts: choose **OK**.
3. **Deck PC:** choose **Client**, then your deck (or press **Auto-detect**).
4. The two PCs find each other on your network. Type the pairing code shown on the game PC. If they don't find each other, press **Allow HaulDeck through Windows Firewall** on both PCs, or type the address shown on the game PC.
5. Pick a layout. Then, on the deck PC, open **Settings → Deck plugin** and press **Install**.

Using one PC for both the game and the deck? Choose **Host** and use your phone, or open an issue: single-PC mode is on the roadmap.

## Using it

Both PCs have two tabs:

* **Home:** what you use while driving. On the deck PC: a **Truck** panel (status, speed and buttons for your layout), a **Music** panel and a **Map** panel (either can be hidden). On the game PC: game and deck status, plus **Full map**.
* **Settings:** layout and presets, recent presses (handy when a key doesn't seem to work), the deck plugin, music on the deck, map settings, phone, network connection and updates.

### Good to know

* **Game plugin waiting:** if HaulDeck updates while the game is running, the new game plugin is used the next time you start the game.
* **Full map** takes 5 to 15 minutes to build and needs a few GB of free disk space for a moment. Build it again after a game update or a new map DLC (HaulDeck tells you when). It uses SCS's official unpacking tool, downloaded from SCS. Nothing from the game is shipped with HaulDeck or uploaded anywhere.
* **Network ports** (local network only): 47800 (PCs talking), 47802 (finding each other), 47805 (phone page). On each PC itself: 47801 (game plugin) and 47803 (deck plugin).
* **Uninstall:** Windows Settings → **Apps → Installed apps → HaulDeck → Uninstall**. You can also delete `hauldeck.dll` from the game's `bin/win_x64/plugins` folder.

## How it fits together

```
 Game PC (Host)                                   Deck PC (Client)
┌───────────────────────────────┐   Wi-Fi or     ┌───────────────────────────────┐
│ ETS2 / ATS                    │   wired LAN    │ HaulDeck app (Client)          │
│  └─ hauldeck.dll (game plugin)│                │  └─ deck plugin (Loupedeck,    │
│       telemetry + input device│                │     Razer or Elgato)           │
│       ▲ localhost             │                │                                │
│ HaulDeck app (Host) ◄─────────┼────────────────┼──►                             │
└───────────────────────────────┘                └───────────────────────────────┘
```

* **`src/GamePlugin`**: C++ plugin that ETS2/ATS loads. It reads telemetry, registers a "HaulDeck" input device, and talks to the HaulDeck app on `127.0.0.1:47801`.
* **`src/HaulDeck.App`**: the Windows app (WPF, .NET 8). Setup wizard, networking, layouts, presets, map, phone page and updates.
* **`src/HaulCore`**: shared map code: reading the game's map files and building the road network.
* **`src/DeckPlugin`**: the Loupedeck / Razer Stream Controller plugin (Logi Actions SDK). Built by GitHub with each release.
* **`src/ElgatoPlugin`**: the Elgato Stream Deck plugin. Plain Node.js with no extra packages.

HaulDeck uses only official SDKs and tools from SCS, Logitech/Loupedeck and Elgato, plus its own code. The map file reader was written from public notes on the format.

## Roadmap

- [x] Game plugin, Host/Client app, discovery, pairing, one-press updates
- [x] Razer Stream Controller / Loupedeck plugin, ready-made with each release
- [x] Layouts, custom layouts and the preset editor (keys and dials)
- [x] Media keys, PC volume and a per-app volume dial
- [x] Live map, plus the full map from your own game files
- [x] Home / Settings app layout
- [ ] Elgato Stream Deck: out of preview after more testing
- [x] Phone: QR code pairing, Truck / Music / Presets pages, keep the screen on
- [ ] Phone: own layouts and page editor
- [ ] Single-PC mode (game and deck on the same PC)
- [ ] Map: proper junction shapes, companies and garages

## Releasing a new version

1. Change the number in the `VERSION` file (for example `0.9.0` → `0.9.1`).
2. Push to `main`.

GitHub builds everything and publishes the release. Every installed copy of HaulDeck then shows an **Update now** button.

## Building from source

GitHub Actions builds everything on every push (see the **Actions** tab), so you only need this to work on the code.

* **App:** .NET 8 SDK. `dotnet publish src/HaulDeck.App -c Release -r win-x64`
* **Game plugin:** Visual Studio with *Desktop development with C++*, plus the [official SCS SDK](https://modding.scssoft.com/wiki/Documentation/Engine/SDK/Telemetry):

  ```
  cmake -S src/GamePlugin -B build/plugin -A x64 -DSCS_SDK_INCLUDE=<path-to-sdk>/include
  cmake --build build/plugin --config Release
  ```
* **Deck plugins:** see `ci/build-deck-plugin.ps1` (Loupedeck) and the `elgato-plugin` job in `.github/workflows/build.yml`.

## Credits

Uses the SCS Software Telemetry/Input SDK and scs_packer, which are downloaded at build or run time and not redistributed in this repo. HaulDeck is a fan project and isn't affiliated with SCS Software, Razer, Logitech/Loupedeck or Elgato. Euro Truck Simulator 2 and American Truck Simulator are trademarks of SCS Software.
