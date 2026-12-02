using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using HaulDeck.Net;
using HaulDeck.Services;

namespace HaulDeck.UI.Pages
{
    /// <summary>Shared bits for both dashboards: settings and maintenance buttons.</summary>
    internal static class DashboardParts
    {
        public static UIElement GeneralSettings(MainWindow main, Action forget, string forgetLabel)
        {
            var s = Settings.Current;
            var autostart = Ui.Check("Start HaulDeck with Windows", s.StartWithWindows);
            autostart.Click += (_, __) =>
            {
                s.StartWithWindows = autostart.IsChecked == true;
                s.Save();
                try { Autostart.Set(s.StartWithWindows); } catch (Exception ex) { Log.Write("Autostart: " + ex.Message); }
            };
            var updates = Ui.Check("Check for updates when HaulDeck starts", s.CheckForUpdates);
            updates.Click += (_, __) => { s.CheckForUpdates = updates.IsChecked == true; s.Save(); };

            return Ui.Stack(
                Ui.Heading("Settings"),
                Ui.Card(Ui.Stack(
                    autostart,
                    updates,
                    Ui.Row(
                        Ui.Secondary("Check for updates", () => _ = main.CheckForUpdateAsync(userAsked: true)),
                        Ui.Secondary(forgetLabel, () =>
                        {
                            if (MessageBox.Show(main, "You'll need to enter a new pairing code next time. Continue?", "HaulDeck",
                                    MessageBoxButton.YesNo) == MessageBoxResult.Yes) forget();
                        }),
                        Ui.Secondary("Start setup over", () =>
                        {
                            if (MessageBox.Show(main, "Go back to the first setup question?", "HaulDeck", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                                main.StartOver();
                        })))));
        }
    }

    // =====================================================================
    // Host dashboard
    // =====================================================================
    public sealed class HostDashboardPage : PageBase
    {
        private readonly TextBlock _gameText, _deckText, _pluginText;
        private readonly Ellipse _gameDot, _deckDot, _pluginDot;
        private readonly TextBlock _speed = new TextBlock { FontSize = 40, FontWeight = FontWeights.Bold, Foreground = Ui.Amber };
        private readonly Border _codeCard;
        private readonly TextBlock _code = new TextBlock { FontSize = 44, FontWeight = FontWeights.Bold, Foreground = Ui.Amber };
        private readonly StackPanel _pluginActions = new StackPanel();

        public HostDashboardPage(MainWindow main) : base(main)
        {
            var s = Settings.Current;
            var game = GameInstaller.Get(s.Game);

            _codeCard = new Border
            {
                Background = Ui.AmberDark, BorderBrush = Ui.Amber, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
                Padding = new Thickness(16, 10, 16, 10), Margin = new Thickness(0, 10, 0, 0),
                Child = Ui.Stack(Ui.Body("A new deck PC wants to pair. Type this code on it:", Ui.Text), _code),
                Visibility = Visibility.Collapsed,
            };

            // Home: game PC status on top, full map underneath.
            var speedBox = Ui.Stack(new TextBlock { Text = "Speed", Foreground = Ui.Muted, FontSize = 13 }, _speed);
            var statusGrid = new Grid();
            statusGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            statusGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var statuses = Ui.Stack(Ui.Status(out _gameText, out _gameDot), Ui.Status(out _deckText, out _deckDot), Ui.Status(out _pluginText, out _pluginDot), _pluginActions);
            Grid.SetColumn(speedBox, 1);
            statusGrid.Children.Add(statuses);
            statusGrid.Children.Add(speedBox);

            var home = HomeParts.Arrange(
                HomeParts.Panel(game.Name, HomeParts.TruckAccent, Ui.Stack(statusGrid, _codeCard),
                    new TextBlock { Text = "Leave HaulDeck open while you drive", Foreground = Ui.Muted, FontSize = 13, VerticalAlignment = VerticalAlignment.Center }),
                MapCards.Host(main), null);

            var settings = Ui.Stack(
                HomeParts.PhoneSection(main),
                NetworkParts.ConnectionPicker(main, isHost: true),
                NetworkParts.FirewallHelper(main),
                DashboardParts.GeneralSettings(main, () => main.Host?.ForgetClients(), "Forget paired decks"));

            Content = Ui.Stack(
                Ui.Title("Game PC"),
                HomeParts.Tabs(0, ("Home", home), ("Settings", settings)));

            CheckPlugin(autoUpdate: true);
        }

        protected override void OnShown()
        {
            Main.Host.StatusChanged += RefreshSoon;
            RefreshEvery(TimeSpan.FromSeconds(3));   // picks up the game starting/stopping for the plugin check
        }

        protected override void OnHidden() { if (Main.Host != null) Main.Host.StatusChanged -= RefreshSoon; }

        private string _pluginNote = "";
        private bool _pluginPending;
        private const string NeededGamePlugin = "0.4.0";   // first game plugin that sends map data

        /// <summary>Keeps the game plugin in step with this version of HaulDeck.</summary>
        private void CheckPlugin(bool autoUpdate)
        {
            var s = Settings.Current;
            var game = GameInstaller.Get(s.Game);
            _pluginActions.Children.Clear();

            if (!GameInstaller.IsGameFolder(s.GameFolder))
            {
                _pluginNote = "Game folder not found";
                _pluginActions.Children.Add(Ui.Row(Ui.Secondary("Choose game again", () => { s.Game = ""; s.Save(); Main.Continue(); })));
                return;
            }
            if (!autoUpdate) return;

            var result = GameInstaller.InstallPlugin(s.GameFolder, game);
            _pluginNote = result switch
            {
                PluginInstallResult.Installed => "Game plugin updated",
                PluginInstallResult.InstalledRestartGame => $"Game plugin updated: restart {game.Name} to use it",
                PluginInstallResult.AlreadyUpToDate => "Game plugin installed",
                PluginInstallResult.GameRunning => $"Plugin update waiting: restart {game.Name} to finish",
                PluginInstallResult.NoEmbeddedPlugin => GameInstaller.IsPluginInstalled(s.GameFolder) ? "Game plugin installed (dev build)" : "No game plugin in this dev build",
                _ => "Couldn't update the game plugin",
            };
            _pluginPending = result == PluginInstallResult.GameRunning;
            if (result == PluginInstallResult.GameRunning || result == PluginInstallResult.Failed)
                _pluginActions.Children.Add(Ui.Row(Ui.Secondary("Try again", () => { CheckPlugin(true); Refresh(); })));
        }

        protected override void Refresh()
        {
            var host = Main.Host;
            if (host == null) return;
            var game = GameInstaller.Get(Settings.Current.Game);

            _gameDot.Fill = host.GameConnected ? Ui.Green : Ui.Muted;
            _gameText.Text = host.GameConnected ? $"{game.Name} connected" : $"Waiting for {game.Name}";

            _deckDot.Fill = host.ClientName != null ? Ui.Green : Ui.Muted;
            _deckText.Text = host.ClientName != null ? $"Deck PC connected: {host.ClientName}" : "Deck PC not connected";

            // An update was waiting for the game to close: do it now.
            if (_pluginPending && !GameInstaller.IsGameRunning(game)) CheckPlugin(autoUpdate: true);

            var note = _pluginNote;
            var ok = _pluginNote.StartsWith("Game plugin") && !_pluginNote.Contains("restart");
            if (host.GameConnected && System.Version.TryParse(host.GamePluginVersion, out var running)
                && running < System.Version.Parse(NeededGamePlugin))
            {
                note = $"The game is still using the old game plugin ({running}). Restart {game.Name} to load the new one.";
                ok = false;
            }
            _pluginDot.Fill = ok ? Ui.Green : Ui.Amber;
            _pluginText.Text = note;

            _codeCard.Visibility = host.PairingCode != null ? Visibility.Visible : Visibility.Collapsed;
            _code.Text = host.PairingCode ?? "";

            var st = host.LastState;
            _speed.Text = st == null ? "—" : $"{st.SpeedMph:0} mph";
        }
    }

    // =====================================================================
    // Client dashboard (with a test pad so you can try it without the deck plugin)
    // =====================================================================
    public sealed class ClientDashboardPage : PageBase
    {
        private readonly TextBlock _linkText, _gameText, _deckText;
        private readonly Ellipse _linkDot, _gameDot, _deckDot;
        private readonly WrapPanel _pad = new WrapPanel();
        private readonly TextBlock _speed = new TextBlock { FontSize = 40, FontWeight = FontWeights.Bold, Foreground = Ui.Amber };
        private bool _mapAutoOpened;
        private readonly TextBlock _recent = new TextBlock { FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 12, Foreground = Ui.Muted };

        private readonly HomeParts.MusicPanel _music;
        private readonly HomeParts.MapPanel _mapPanel;
        private DateTime _lastSlowRefresh;

        public ClientDashboardPage(MainWindow main, int tab = 0) : base(main)
        {
            var s = Settings.Current;
            var brand = DeckDetector.Get(s.DeckBrand);
            var layoutName = s.Layout == "custom" ? "Custom" : Catalog.Presets.FirstOrDefault(p => p.Id == s.Layout)?.Name ?? s.Layout;

            BuildPad();

            // ---------- Home ----------
            var statusRow = new WrapPanel();
            foreach (var st in new[] { Ui.Status(out _linkText, out _linkDot), Ui.Status(out _gameText, out _gameDot), Ui.Status(out _deckText, out _deckDot) })
            {
                st.Margin = new Thickness(0, 2, 24, 2);
                statusRow.Children.Add(st);
            }
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
            var speedBox = Ui.Stack(new TextBlock { Text = "Speed", Foreground = Ui.Muted, FontSize = 13 }, _speed);
            DockPanel.SetDock(speedBox, Dock.Right);
            top.Children.Add(speedBox);
            top.Children.Add(statusRow);

            var truck = HomeParts.Panel("Truck", HomeParts.TruckAccent, Ui.Stack(top, _pad),
                new TextBlock { Text = "Layout: " + layoutName, Foreground = Ui.Muted, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
            _music = s.ShowMusicPanel ? new HomeParts.MusicPanel(main) : null;
            _mapPanel = s.ShowMapPanel ? new HomeParts.MapPanel(main) : null;
            var home = HomeParts.Arrange(truck, _music?.Element, _mapPanel?.Element);

            // ---------- Settings ----------
            var showMusic = Ui.Check("Show the Music panel on Home", s.ShowMusicPanel);
            var showMap = Ui.Check("Show the Map panel on Home", s.ShowMapPanel);
            showMusic.Click += (_, __) => { s.ShowMusicPanel = showMusic.IsChecked == true; s.Save(); Main.Show(new ClientDashboardPage(Main, 1)); };
            showMap.Click += (_, __) => { s.ShowMapPanel = showMap.IsChecked == true; s.Save(); Main.Show(new ClientDashboardPage(Main, 1)); };

            var settings = Ui.Stack(
                Ui.Heading("Buttons"),
                Ui.Card(Ui.Stack(
                    Ui.Body($"Layout: {layoutName}. The layout decides which buttons your deck, the Truck panel and your phone show.", Ui.Text),
                    Ui.Row(Ui.Secondary("Change layout", () => Navigate(new LayoutPage(Main))),
                           Ui.Primary("Presets", () => Navigate(new PresetsPage(Main)))))),
                Ui.Heading("Recent presses"),
                Ui.Body("Newest at the top. \"touch\" lines are what the deck's screen felt. \"deck\" lines are what was sent to the truck. If a touch shows up but nothing was sent right after it, the deck plugin skipped it."),
                Ui.Card(_recent),
                Ui.Heading("Home page"),
                Ui.Card(Ui.Stack(showMusic, showMap)),
                DeckPluginCard.Create(main),
                ExtrasCard.Create(main),
                MapCards.Client(main),
                HomeParts.PhoneSection(main),
                NetworkParts.ConnectionPicker(main, isHost: false),
                DashboardParts.GeneralSettings(main, () => { main.Client?.Forget(); main.Continue(); }, "Forget game PC"));

            Content = Ui.Stack(
                Ui.Title("Deck PC" + (brand != null ? $": {brand.Name} {s.DeckModel}" : "")),
                HomeParts.Tabs(tab, ("Home", home), ("Settings", settings)));
        }

        private void BuildPad()
        {
            _pad.Children.Clear();
            foreach (var id in Catalog.ActionsForCurrentLayout())
            {
                var action = Catalog.Find(id);
                if (action == null) continue;   // gauges aren't buttons
                var b = Ui.Secondary(action.Label, null);
                b.Tag = action.Id;
                b.Width = 140;
                b.Height = 64;
                b.Margin = new Thickness(0, 0, 10, 10);
                b.FontSize = 13;
                // Works like a real deck key: the control is held for as long as you hold the
                // mouse button (engine starter, suspension, trailer brake), and a quick click is a tap.
                // The flash shows it was sent (amber) or that the link was down (red).
                b.PreviewMouseLeftButtonDown += (_, e) =>
                {
                    e.Handled = true;
                    b.CaptureMouse();   // so letting go anywhere still counts as "release"
                    var sent = Main.Client?.Down(action.Id) == true;
                    b.BorderBrush = sent ? Ui.Amber : Ui.Red;
                    b.BorderThickness = new Thickness(2);
                };
                b.PreviewMouseLeftButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    if (b.IsMouseCaptured) b.ReleaseMouseCapture();
                };
                b.LostMouseCapture += (_, __) =>
                {
                    Main.Client?.Up(action.Id);
                    b.BorderThickness = new Thickness(1);
                    Refresh();
                };
                _pad.Children.Add(b);
            }

            // Presets: keys toggle/run, dials get ◀ press ▶ buttons.
            foreach (var preset in Settings.Current.Presets)
            {
                var p = preset;
                if (!p.IsDial)
                {
                    var b = Ui.Secondary("★ " + p.Name, () => Main.Client?.Presets.Trigger(p.Id));
                    b.Tag = "preset:" + p.Id;
                    b.Width = 140; b.Height = 64; b.FontSize = 13;
                    b.Margin = new Thickness(0, 0, 10, 10);
                    _pad.Children.Add(b);
                }
                else
                {
                    var group = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 10, 10) };
                    Button Mini(string text, Action a)
                    {
                        var m = Ui.Secondary(text, a);
                        m.Height = 64; m.Padding = new Thickness(10, 4, 10, 4); m.FontSize = 13;
                        return m;
                    }
                    group.Children.Add(Mini("◀", () => Main.Client?.Presets.Turn(p.Id, -1)));
                    group.Children.Add(Mini("◎ " + p.Name, () => Main.Client?.Presets.DialPress(p.Id)));
                    group.Children.Add(Mini("▶", () => Main.Client?.Presets.Turn(p.Id, 1)));
                    _pad.Children.Add(group);
                }
            }
        }

        protected override void OnShown()
        {
            Main.Client.StatusChanged += RefreshSoon;
            RefreshEvery(TimeSpan.FromSeconds(2));   // music volume and map status change without events
        }
        protected override void OnHidden() { if (Main.Client != null) Main.Client.StatusChanged -= RefreshSoon; }

        protected override void Refresh()
        {
            var c = Main.Client;
            if (c == null) return;

            _linkDot.Fill = c.State == LinkState.Connected ? Ui.Green : c.State == LinkState.Failed ? Ui.Red : Ui.Amber;
            _linkText.Text = c.State == LinkState.Connected ? $"Connected to {c.HostName}" : (string.IsNullOrEmpty(c.StatusText) ? "Not connected" : c.StatusText);

            if (Settings.Current.MapAutoOpen && c.State == LinkState.Connected && !Main.MapOpen && !_mapAutoOpened)
            {
                _mapAutoOpened = true;   // once per dashboard visit, so closing it sticks
                Main.OpenMap();
            }

            var gameUp = c.State == LinkState.Connected && c.GameConnected && c.LastState?.SdkActive == true;
            _gameDot.Fill = gameUp ? Ui.Green : Ui.Muted;
            _gameText.Text = gameUp ? "Game running" : "Game not running";

            _deckDot.Fill = c.DeckPluginConnected ? Ui.Green : Ui.Muted;
            _deckText.Text = c.DeckPluginConnected ? "Deck plugin connected" : (Settings.Current.DeckBrand == "elgato" ? "Deck plugin not connected (install it below, then open the Stream Deck app)" : "Deck plugin not connected (install it below, then open the Loupedeck app)");

            var st = c.LastState;
            _speed.Text = st == null ? "—" : $"{st.SpeedMph:0} mph";
            if (DateTime.UtcNow - _lastSlowRefresh > TimeSpan.FromSeconds(2))
            {
                _lastSlowRefresh = DateTime.UtcNow;
                _music?.Refresh();
                _mapPanel?.Refresh();
            }
            var recent = c.RecentInputs;
            _recent.Text = recent.Length == 0 ? "Nothing pressed yet." : string.Join("\n", recent);

            foreach (var child in _pad.Children.OfType<Button>())
            {
                if (child.BorderThickness.Left > 1) continue;   // mid-flash, leave it
                var tag = child.Tag as string ?? "";
                var on = tag.StartsWith("preset:")
                    ? c.Presets.IsRunning(tag.Substring(7))
                    : st != null && IsOn(tag, st);
                var border = on ? Ui.Green : Ui.Line;
                var bg = on ? OnBackground : System.Windows.Media.Brushes.Transparent;
                if (!ReferenceEquals(child.BorderBrush, border)) child.BorderBrush = border;
                if (!ReferenceEquals(child.Background, bg)) child.Background = bg;
            }
        }

        private static readonly System.Windows.Media.SolidColorBrush OnBackground = CreateOnBackground();

        private static System.Windows.Media.SolidColorBrush CreateOnBackground()
        {
            var b = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x1F, 0x3B, 0x27));
            b.Freeze();
            return b;
        }

        public static bool IsOn(string id, TruckState s) => id switch
        {
            "lights" => s.LowBeam || s.LightParking,
            "high_beam" => s.HighBeam,
            "hazards" => s.Hazards,
            "beacon" => s.Beacon,
            "blinker_left" => s.BlinkerLeft,
            "blinker_right" => s.BlinkerRight,
            "engine" => s.Engine,
            "electric" => s.Electric,
            "parking_brake" => s.ParkingBrake,
            "wipers" => s.Wipers,
            "diff_lock" => s.DiffLock,
            "cruise" => s.Cruise > 0.1f,
            "trailer" => s.TrailerConnected,
            "lift_axle" => s.LiftAxle,
            "trailer_lift_axle" => s.TrailerLiftAxle,
            _ => false,
        };
    }
}
