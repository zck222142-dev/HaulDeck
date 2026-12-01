using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using HaulDeck.Services;

namespace HaulDeck.UI.Pages
{
    // =====================================================================
    // Install (first run from Downloads)
    // =====================================================================
    public sealed class InstallPage : PageBase
    {
        public InstallPage(MainWindow main) : base(main)
        {
            var desktop = Ui.Check("Add a desktop shortcut", true);
            var error = Ui.Body("", Ui.Red);

            Content = Ui.Stack(
                Ui.Title("Install HaulDeck"),
                Ui.Subtitle("HaulDeck will install itself for your Windows user. No admin rights needed. It gets a Start menu entry and can be removed from Settings > Apps."),
                desktop,
                Ui.Row(
                    Ui.Primary("Install", () =>
                    {
                        if (SelfInstaller.InstallAndRelaunch(desktop.IsChecked == true, out var err))
                            Application.Current.Shutdown();
                        else
                            error.Text = "Install failed: " + err;
                    }),
                    Ui.Secondary("Run without installing", () =>
                    {
                        SelfInstaller.SkippedThisRun = true;
                        Main.Continue();
                    })),
                error);
        }
    }

    // =====================================================================
    // Step 1: role
    // =====================================================================
    public sealed class RolePage : PageBase
    {
        public RolePage(MainWindow main) : base(main)
        {
            Content = Ui.Stack(
                Ui.Title("What is this PC?"),
                Ui.Subtitle("Install HaulDeck on both PCs. Pick the role for this one."),
                Ui.Choice("Host: the game PC",
                    "This PC runs Euro Truck Simulator 2 or American Truck Simulator. It can be a desktop, laptop or handheld PC.",
                    () => Pick(DeviceRole.Host)),
                Ui.Choice("Client: the deck PC",
                    "Your stream deck is plugged into this PC.",
                    () => Pick(DeviceRole.Client)),
                Ui.Body("Game and deck on the same PC? Coming in a later update."));
        }

        private void Pick(DeviceRole role)
        {
            var s = Settings.Current;
            s.Role = role;
            s.SetupDone = false;
            s.Save();
            Main.Continue();
        }
    }

    // =====================================================================
    // Host step 2: game
    // =====================================================================
    public sealed class HostGamePage : PageBase
    {
        private readonly TextBlock _result = Ui.Body("");
        private readonly StackPanel _actions = new StackPanel();

        public HostGamePage(MainWindow main) : base(main)
        {
            Content = Ui.Stack(
                Ui.Title("Which game?"),
                Ui.Subtitle("HaulDeck will find the game and install its game plugin for you."),
                Ui.Choice("American Truck Simulator", "ATS", () => Pick(GameInstaller.Ats)),
                Ui.Choice("Euro Truck Simulator 2", "ETS2", () => Pick(GameInstaller.Ets2)),
                _result,
                _actions,
                Ui.Row(Ui.Secondary("Back", () => main.StartOver())));
        }

        private void Pick(GameInfo game)
        {
            _actions.Children.Clear();
            var folder = GameInstaller.FindGameFolder(game);
            if (folder == null)
            {
                _result.Foreground = Ui.Text;
                _result.Text = $"Couldn't find {game.Name} automatically. Show HaulDeck the game folder (the one that contains \"bin\").";
                _actions.Children.Add(Ui.Row(Ui.Primary("Browse…", () => Browse(game))));
                return;
            }
            Install(game, folder);
        }

        private void Browse(GameInfo game)
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = $"Select the {game.Name} folder" };
            if (dlg.ShowDialog(Main) != true) return;
            if (!GameInstaller.IsGameFolder(dlg.FolderName))
            {
                _result.Foreground = Ui.Red;
                _result.Text = "That folder doesn't look right. Pick the one that contains the \"bin\" folder.";
                return;
            }
            Install(game, dlg.FolderName);
        }

        private void Install(GameInfo game, string folder)
        {
            _actions.Children.Clear();
            var result = GameInstaller.InstallPlugin(folder, game);
            switch (result)
            {
                case PluginInstallResult.Installed:
                case PluginInstallResult.AlreadyUpToDate:
                    Save(game, folder);
                    return;

                case PluginInstallResult.GameRunning:
                    _result.Foreground = Ui.Amber;
                    _result.Text = $"Close {game.Name} first, then press Try again. The game locks its plugin files while it runs.";
                    _actions.Children.Add(Ui.Row(Ui.Primary("Try again", () => Install(game, folder))));
                    return;

                case PluginInstallResult.NoEmbeddedPlugin:
                    _result.Foreground = Ui.Amber;
                    _result.Text = "This is a development build without the game plugin inside. Download HaulDeck from the releases page instead.";
                    _actions.Children.Add(Ui.Row(Ui.Secondary("Continue anyway", () => Save(game, folder))));
                    return;

                default:
                    _result.Foreground = Ui.Red;
                    _result.Text = "Couldn't copy the plugin into the game folder. If the game is in Program Files, try running HaulDeck as administrator once.";
                    _actions.Children.Add(Ui.Row(Ui.Primary("Try again", () => Install(game, folder))));
                    return;
            }
        }

        private void Save(GameInfo game, string folder)
        {
            var s = Settings.Current;
            s.Game = game.Id;
            s.GameFolder = folder;
            s.Save();
            Main.Continue();
        }
    }

    // =====================================================================
    // Client step 2: deck
    // =====================================================================
    public sealed class ClientDeckPage : PageBase
    {
        private readonly StackPanel _detected = new StackPanel();

        public ClientDeckPage(MainWindow main) : base(main)
        {
            var brands = new StackPanel();
            foreach (var brand in DeckDetector.Brands)
            {
                var b = brand;
                var choice = Ui.Choice(b.Name, string.Join(" · ", b.Models), () => PickBrand(b), b.Supported ? null : "Coming soon");
                choice.IsEnabled = b.Supported;
                brands.Children.Add(choice);
            }

            Content = Ui.Stack(
                Ui.Title("Which stream deck?"),
                Ui.Subtitle("Press Auto-detect to look for your deck's software, or pick the brand yourself."),
                Ui.Primary("Auto-detect", AutoDetect),
                _detected,
                Ui.Heading("Or choose"),
                brands,
                Ui.Row(Ui.Secondary("Back", () => main.StartOver())));
        }

        private void AutoDetect()
        {
            _detected.Children.Clear();
            var found = DeckDetector.Detect();
            if (found.Count == 0)
            {
                _detected.Children.Add(Ui.Body("No deck software found. Install your deck's software (for a Razer Stream Controller, that's the Loupedeck software), or pick the brand below.", Ui.Text));
                return;
            }
            _detected.Children.Add(Ui.Heading("Found on this PC"));
            foreach (var f in found)
            {
                var sw = f;
                var brand = DeckDetector.Get(sw.BrandId);
                var note = sw.Running ? "running" : "installed";
                var choice = Ui.Choice(sw.Name, $"{note} · works with {string.Join(", ", brand.Models)}",
                    () => PickBrand(brand), brand.Supported ? null : "Coming soon");
                choice.IsEnabled = brand.Supported;
                _detected.Children.Add(choice);
            }
            // Razer decks run on the Loupedeck software, so offer Razer too when it's found.
            if (found.Any(f => f.BrandId == "loupedeck"))
                _detected.Children.Add(Ui.Choice("Razer Stream Controller / X", "Runs on the Loupedeck software", () => PickBrand(DeckDetector.Get("razer"))));
        }

        private void PickBrand(DeckBrand brand)
        {
            if (brand.Models.Length == 1) { Save(brand, brand.Models[0]); return; }
            var models = new StackPanel();
            foreach (var m in brand.Models)
            {
                var model = m;
                models.Children.Add(Ui.Choice($"{brand.Name} {model}", brand.Software, () => Save(brand, model)));
            }
            Navigate(new PageWrapper(Main, Ui.Stack(
                Ui.Title("Which model?"),
                Ui.Subtitle($"Pick your {brand.Name} deck."),
                models,
                Ui.Row(Ui.Secondary("Back", () => Navigate(new ClientDeckPage(Main)))))));
        }

        private void Save(DeckBrand brand, string model)
        {
            var s = Settings.Current;
            s.DeckBrand = brand.Id;
            s.DeckModel = model;
            s.Save();
            Main.Continue();
        }
    }

    /// <summary>For simple one-off screens built inline.</summary>
    public sealed class PageWrapper : PageBase
    {
        public PageWrapper(MainWindow main, UIElement content) : base(main) { Content = content; }
    }
}
