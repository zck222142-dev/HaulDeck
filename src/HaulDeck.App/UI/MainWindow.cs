using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HaulDeck.Net;
using HaulDeck.Services;
using HaulDeck.UI;
using HaulDeck.UI.Pages;

namespace HaulDeck
{
    /// <summary>The one window. Pages are swapped into the middle; the update bar sits on top.</summary>
    public sealed class MainWindow : Window
    {
        private readonly ContentControl _page = new ContentControl();
        private readonly Border _updateBar;
        private readonly TextBlock _updateText;
        private readonly Button _updateButton;
        private UpdateInfo _pendingUpdate;

        public HostService Host { get; private set; }
        public ClientService Client { get; private set; }

        public MainWindow()
        {
            Title = "HaulDeck";
            Width = 1000;
            Height = 780;
            MinWidth = 600;
            MinHeight = 500;
            Background = Ui.Bg;
            FontFamily = Ui.Font;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;

            // ---- top bar ----
            var brand = new TextBlock { FontSize = 20, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
            brand.Inlines.Add(new System.Windows.Documents.Run("Haul") { Foreground = Ui.Text });
            brand.Inlines.Add(new System.Windows.Documents.Run("Deck") { Foreground = Ui.Amber });
            var version = new TextBlock { Text = AppInfo.VersionText, Foreground = Ui.Muted, FontSize = 12, Margin = new Thickness(10, 6, 0, 0) };
            var brandRow = new StackPanel { Orientation = Orientation.Horizontal };
            brandRow.Children.Add(brand);
            brandRow.Children.Add(version);

            var topBar = new Border
            {
                BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(28, 16, 28, 16),
                Child = brandRow,
            };

            // ---- update bar (hidden until an update is found) ----
            _updateText = new TextBlock { Foreground = Ui.AmberDark, FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            _updateButton = new Button
            {
                Content = "Update now", Margin = new Thickness(16, 0, 0, 0), Padding = new Thickness(14, 6, 14, 6),
                Background = Ui.AmberDark, Foreground = Ui.Amber, BorderThickness = new Thickness(0), Cursor = System.Windows.Input.Cursors.Hand,
            };
            _updateButton.Click += async (_, __) => await RunUpdateAsync();
            var updateRow = new StackPanel { Orientation = Orientation.Horizontal };
            updateRow.Children.Add(_updateText);
            updateRow.Children.Add(_updateButton);
            _updateBar = new Border { Background = Ui.Amber, Padding = new Thickness(28, 10, 28, 10), Child = updateRow, Visibility = Visibility.Collapsed };

            // ---- page area ----
            var scroller = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(28, 24, 28, 28),
                Content = _page,
            };

            var root = new DockPanel();
            DockPanel.SetDock(topBar, Dock.Top);
            DockPanel.SetDock(_updateBar, Dock.Top);
            root.Children.Add(topBar);
            root.Children.Add(_updateBar);
            root.Children.Add(scroller);
            Content = root;

            Loaded += async (_, __) =>
            {
                StartFlow();
                await CheckForUpdateAsync(userAsked: false);
            };
            Closed += (_, __) =>
            {
                _map?.Close();
                HaulDeck.Map.MapStore.SaveAll();
                Host?.Dispose();
                Client?.Dispose();
                Phone.Dispose();
            };
        }

        // ================= navigation =================

        public void Show(UIElement page) => _page.Content = page;

        private void StartFlow()
        {
            if (!AppInfo.IsInstalled && !SelfInstaller.SkippedThisRun && !SelfInstaller.UserDeclinedInstall)
            {
                Show(new InstallPage(this));
                return;
            }
            Continue();
        }

        /// <summary>Picks the right page from saved settings.</summary>
        public void Continue()
        {
            var s = Settings.Current;
            if (s.Role == DeviceRole.None) { Show(new RolePage(this)); return; }

            if (s.Role == DeviceRole.Host)
            {
                if (string.IsNullOrEmpty(s.Game)) { Show(new HostGamePage(this)); return; }
                EnsureHost();
                Show(s.SetupDone ? (UIElement)new HostDashboardPage(this) : new HostConnectPage(this));
                return;
            }

            if (string.IsNullOrEmpty(s.DeckBrand)) { Show(new ClientDeckPage(this)); return; }
            EnsureClient();
            if (string.IsNullOrEmpty(s.PairToken)) { Show(new ClientConnectPage(this)); return; }
            if (string.IsNullOrEmpty(s.Layout)) { Show(new LayoutPage(this)); return; }
            Show(new ClientDashboardPage(this));
        }

        public void EnsureHost()
        {
            if (Host != null) return;
            Client?.Dispose();
            Client = null;
            Host = new HostService();
            Host.Start();
            StartPhone();
        }

        public void EnsureClient()
        {
            if (Client != null) return;
            Host?.Dispose();
            Host = null;
            Client = new ClientService();
            Client.Start();
            StartPhone();
        }

        // ================= phone as a deck =================

        public PhoneServer Phone { get; } = new PhoneServer();
        private DateTime _phoneVolumeAt;
        private int? _phoneVolume;

        /// <summary>Starts (or stops) the phone page, wired to whichever role this PC has.</summary>
        public void StartPhone()
        {
            Phone.OnInput = (type, action) =>
            {
                if (Client != null)
                    return type switch { "down" => Client.Down(action, "phone"), "up" => Client.Up(action, "phone"), _ => Client.Press(action, "phone") };
                return Host?.GameInput(type, action) ?? false;
            };
            Phone.GetLayout = () =>
            {
                var ids = Catalog.ActionsForCurrentLayout().Where(id => Catalog.Find(id) != null).ToList();
                foreach (var m in Catalog.MusicKeys.Concat(new[] { "pc_app_vol_down", "pc_app_vol_up" }))
                    if (!ids.Contains(m)) ids.Add(m);
                return ids;
            };
            Phone.GetPresets = () => Client == null
                ? Enumerable.Empty<(string, string, bool)>()
                : Settings.Current.Presets.Where(p => p.Kind != "dial").OrderBy(p => p.Slot).Select(p => (p.Id, p.Name, p.Repeat)).ToList();
            Phone.OnPreset = id => Dispatcher.BeginInvoke(new Action(() => Client?.Presets.Trigger(id)));
            Phone.GetStatus = () =>
            {
                TruckState st; bool link, game; string name;
                if (Client != null)
                {
                    st = Client.LastState;
                    link = Client.State == LinkState.Connected;
                    game = link && Client.GameConnected && st?.SdkActive == true;
                    name = Client.HostName;
                }
                else
                {
                    st = Host?.LastState;
                    link = true;
                    game = Host?.GameConnected == true && st?.SdkActive == true;
                    name = Environment.MachineName;
                }
                var on = st == null ? new List<string>() : Catalog.All.Select(a => a.Id).Where(id => ClientDashboardPage.IsOn(id, st)).ToList();
                var app = Settings.Current.VolumeApp;
                if (DateTime.UtcNow - _phoneVolumeAt > TimeSpan.FromSeconds(1))   // asking Windows is slowish: once a second
                {
                    _phoneVolumeAt = DateTime.UtcNow;
                    try { _phoneVolume = string.IsNullOrEmpty(app) ? null : Services.PcExtras.GetAppVolume(app); } catch { _phoneVolume = null; }
                }
                var vol = _phoneVolume;
                var running = Client?.Presets.RunningIds.ToList() ?? new List<string>();
                return new
                {
                    link, game, name, on, running,
                    speed = st == null ? 0 : Math.Round(st.SpeedMph), unit = "mph",
                    cruise = st == null || st.Cruise < 0.5 ? 0 : Math.Round(st.Cruise * 2.23694),
                    music = new { app = app ?? "", volume = vol },
                };
            };

            if (Settings.Current.PhoneEnabled) Phone.Start();
            else Phone.Dispose();
        }

        // ================= live map (deck PC) =================

        private HaulDeck.Map.LiveMapWindow _map;
        public bool MapOpen => _map != null;

        public void OpenMap()
        {
            if (_map != null) { _map.Activate(); return; }
            var s = Settings.Current;
            var monitors = Services.Monitors.List();
            var monitor = monitors.FirstOrDefault(m => m.Name == s.MapMonitor) ?? monitors.LastOrDefault();
            _map = new HaulDeck.Map.LiveMapWindow(() => Client?.LastState, monitor, () => Client?.FullMapStatus ?? "");
            var client = Client;
            Action onMap = () => Dispatcher.BeginInvoke(new Action(() => _map?.FullMapUpdated()));
            if (client != null) client.FullMapChanged += onMap;
            _map.Closed += (_, __) => { if (client != null) client.FullMapChanged -= onMap; _map = null; };
            _map.Show();
        }

        public void CloseMap() => _map?.Close();

        /// <summary>Restarts the host/client after the network connection choice changes.</summary>
        public void RestartNetworking()
        {
            if (Host != null) { Host.Dispose(); Host = null; EnsureHost(); }
            if (Client != null) { Client.Dispose(); Client = null; EnsureClient(); }
            Continue();   // rebuild the current page against the new service
        }

        /// <summary>Wipes setup and goes back to the first question.</summary>
        public void StartOver()
        {
            Host?.Dispose(); Host = null;
            Client?.Dispose(); Client = null;
            var s = Settings.Current;
            s.Role = DeviceRole.None;
            s.SetupDone = false;
            s.Game = "";
            s.DeckBrand = "";
            s.DeckModel = "";
            s.Layout = "";
            s.Save();
            Continue();
        }

        // ================= updates =================

        public async Task CheckForUpdateAsync(bool userAsked)
        {
            if (!userAsked && !Settings.Current.CheckForUpdates) return;
            var info = await Updater.CheckAsync();
            if (info == null)
            {
                if (userAsked)
                    MessageBox.Show(this, "Couldn't reach GitHub to check for updates. Check your internet connection.", "HaulDeck");
                return;
            }
            if (!info.IsNewer)
            {
                if (userAsked)
                    MessageBox.Show(this, $"You're up to date ({AppInfo.VersionText}).", "HaulDeck");
                return;
            }
            _pendingUpdate = info;
            _updateText.Text = $"HaulDeck {info.Tag} is available.";
            _updateBar.Visibility = Visibility.Visible;
        }

        private async Task RunUpdateAsync()
        {
            if (_pendingUpdate == null) return;
            _updateButton.IsEnabled = false;
            _updateButton.Content = "Downloading…";
            var ok = await Updater.DownloadAndRestartAsync(_pendingUpdate, p =>
                Dispatcher.Invoke(() => _updateButton.Content = $"Downloading… {p}%"));
            if (!ok)
            {
                _updateButton.IsEnabled = true;
                _updateButton.Content = "Retry update";
                MessageBox.Show(this, "The update couldn't be downloaded. Try again in a moment.", "HaulDeck");
                return;
            }
            Application.Current.Shutdown();
        }
    }
}
