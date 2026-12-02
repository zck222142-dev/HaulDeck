# HaulDeck

Control your truck in **Euro Truck Simulator 2** and **American Truck Simulator** from a stream deck, even when the game runs on a different PC than the deck. That PC can be a desktop, a laptop or a handheld.

* Deck buttons light up to show what the truck is actually doing: lights, parking brake, trailer attached, and so on.
* Presses go straight into the game through SCS's official input SDK. No faked key presses, and the game doesn't need to be the focused window.
* **Presets:** build your own routines in the app from taps, holds, waits and "only if" conditions. A preset can repeat until pressed again (like a siren made from both horns) or run on a dial (a cruise speed dial, for example). **Create** puts it on your deck.
* The two PCs connect over your home network, Wi-Fi or wired. You choose which connection to use, or leave it on Automatic.
* It's built only on official SDKs: the SCS Telemetry/Input SDK and the deck makers' plugin SDKs.

> **Status: early development.** Not ready for players yet. See the roadmap below.

## How it fits together

```
 Game PC (Host)                                   Deck PC (Client)
┌───────────────────────────────┐   LAN (Wi-Fi)  ┌───────────────────────────────┐
│ ETS2 / ATS                    │                │ HaulDeck app (Client mode)     │
│  └─ hauldeck.dll (game plugin)│                │  └─ deck plugin (Loupedeck,    │
│       telemetry + input device│                │     Razer or Elgato)           │
│       ▲ localhost             │                │                                │
│ HaulDeck app (Host mode) ◄────┼────────────────┼──► (Wi-Fi or wired)            │
└───────────────────────────────┘                └───────────────────────────────┘
```

* **`src/GamePlugin`**: C++ plugin that ETS2/ATS loads. It reads telemetry, registers a "HaulDeck" input device, and talks to the Host app on `127.0.0.1:47801`.
* **HaulDeck app**: a single installer. On first run it asks whether this PC is the **Host** (game) or the **Client** (deck), then walks you through setup.
* **`src/DeckPlugin`**: the Loupedeck / Razer Stream Controller plugin. GitHub builds it with each release, and **Install deck plugin** in the app downloads it. Nothing else is needed on the deck PC. (Building it on your own PC is still there as an advanced option, and needs the free .NET 8 SDK.)
* **`src/ElgatoPlugin`**: the Elgato Stream Deck plugin (preview). Plain Node.js with no extra packages. **Install Stream Deck plugin** in the app downloads it, and the Stream Deck software installs it.

## Optional extras

* **Live map:** a map window on the deck PC that follows your truck. It learns as you drive: the game only reports where the truck is, so HaulDeck draws and saves every road you drive, and adds cities as you pick up and deliver jobs. It also shows your speed, the speed limit, your job and the GPS distance left.
* **Full map (optional):** on the game PC, **Build full map** reads every road and city from your own game files, including the map DLCs you own, using SCS's official unpacking tool (scs_packer). The deck PC gets a copy and draws all roads dimmed, with the roads you've driven highlighted. Nothing from the game is published or shipped with HaulDeck. Map files are read with HaulDeck's own code, written from public notes on the format.
* **Phone as a deck (preview):** turn on **Settings → Phone as a deck** on either PC, open the address it shows in your phone's browser (same Wi-Fi), and type the pairing code. Your phone gets big touch buttons for your layout, with held buttons working like on a deck. "Add to Home Screen" makes it open like an app. No app store and nothing to install on the phone.
* **Deck PC sound and media keys:** play/pause, next and previous, PC volume, and a volume dial for one app you choose on the deck PC (any app that plays sound, such as your browser or a music player).

## The app

Both PCs have two tabs:

* **Home:** what you use while driving. On the deck PC: a **Truck** panel (status, speed and test buttons for your layout), a **Music** panel and a **Map** panel (either can be hidden in Settings). On the game PC: game and deck PC status, plus **Full map**.
* **Settings:** layout and presets, recent presses, the deck plugin, the phone, network connection, updates.

## Install (once released)

1. Download the installer from the **[HaulDeck page](https://zck222142-dev.github.io/HaulDeck/)** and run it on **both** PCs.
2. **Host:** choose ETS2 or ATS. HaulDeck installs the game plugin for you.
3. **Client:** choose your deck, or press **Auto-detect**.
4. The two PCs find each other on your network, Wi-Fi or wired. Type the pairing code shown on the game PC.
5. Pick a layout (**Essentials**, **Full Cockpit**, **Heavy Haul**) or **Custom setup**. It's applied to your deck automatically.

## Roadmap

- [x] Repo, automatic builds
- [x] Game plugin: telemetry, input device, local bridge
- [x] HaulDeck app: Host/Client setup wizard, LAN discovery, pairing, one-press updates
- [x] Razer Stream Controller / Loupedeck plugin (built on the deck PC with one button in the app)
- [x] Three premade layouts + custom (test pad)
- [x] Layouts on the deck: one "HaulDeck Layout" key opens your chosen layout and follows changes made in the app
- [x] Preset editor: keys and dials, repeat on/off, conditions, starter templates
- [x] Deck plugin ready-made with each release (no SDK needed on the deck PC)
- [x] Extras: media keys, PC volume and a per-app volume dial on the deck PC
- [x] Live map that learns the roads as you drive
- [x] Elgato Stream Deck plugin (preview)

## Releasing a new version

1. Change the number in the `VERSION` file (for example `0.1.0` → `0.2.0`).
2. Push to `main`.

GitHub builds everything and publishes the release. Every installed copy of HaulDeck then shows an **Update now** button.

## Building from source

GitHub Actions builds everything on every push (see the **Actions** tab), so you only need this to work on the code.

**Game plugin:** needs Visual Studio with *Desktop development with C++*, plus the [official SCS SDK](https://modding.scssoft.com/wiki/Documentation/Engine/SDK/Telemetry):

```
cmake -S src/GamePlugin -B build/plugin -A x64 -DSCS_SDK_INCLUDE=<path-to-sdk>/include
cmake --build build/plugin --config Release
```

Copy `build/plugin/Release/hauldeck.dll` to `<game folder>/bin/win_x64/plugins/`.

## Credits

Uses the SCS Software Telemetry/Input SDK, which is downloaded at build time and not redistributed in this repo. HaulDeck isn't affiliated with SCS Software, Razer, Logitech/Loupedeck or Elgato.
