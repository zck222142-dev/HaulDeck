using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;
using HaulDeck.Net;
using HaulDeck.Services;

namespace HaulDeck.UI.Pages
{
    // =====================================================================
    // Host: waiting for the deck PC + pairing code
    // =====================================================================
    public sealed class HostConnectPage : PageBase
    {
        private readonly TextBlock _gameText, _deckText;
        private readonly Ellipse _gameDot, _deckDot;
        private readonly Border _codeCard;
        private readonly TextBlock _code = new TextBlock { FontSize = 56, FontWeight = FontWeights.Bold, Foreground = Ui.Amber, Margin = new Thickness(0, 4, 0, 4) };
        private readonly TextBlock _codeFor = Ui.Body("");
        private readonly TextBlock _error = Ui.Body("", Ui.Red);

        public HostConnectPage(MainWindow main) : base(main)
        {
            var game = GameInstaller.Get(Settings.Current.Game);
            var gameRow = Ui.Status(out _gameText, out _gameDot);
            var deckRow = Ui.Status(out _deckText, out _deckDot);

            _codeCard = Ui.Card(Ui.Stack(
                Ui.Body("Pairing code: type this on your deck PC", Ui.Text),
                _code,
                _codeFor));
            _codeCard.Visibility = Visibility.Collapsed;

            Content = Ui.Stack(
                Ui.Title("Connect your deck PC"),
                Ui.Subtitle($"Open HaulDeck on the PC with your stream deck and choose Client. It will find this PC ({Environment.MachineName}) automatically."),
                Ui.Card(Ui.Stack(gameRow, deckRow)),
                _codeCard,
                _error,
                NetworkParts.FirewallHelper(main),
                NetworkParts.ConnectionPicker(main, isHost: true),
                Ui.Row(Ui.Secondary("Back", () => main.StartOver())));
        }

        protected override void OnShown() => Main.Host.StatusChanged += RefreshSoon;
        protected override void OnHidden() { if (Main.Host != null) Main.Host.StatusChanged -= RefreshSoon; }

        protected override void Refresh()
        {
            var host = Main.Host;
            if (host == null) return;

            if (Settings.Current.SetupDone && host.ClientName != null)
            {
                Navigate(new HostDashboardPage(Main));
                return;
            }

            var game = GameInstaller.Get(Settings.Current.Game);
            _gameDot.Fill = host.GameConnected ? Ui.Green : Ui.Muted;
            _gameText.Text = host.GameConnected ? $"{game.Name} is running" : $"Waiting for {game.Name} (you can start it now or later)";

            _deckDot.Fill = host.ClientName != null ? Ui.Green : host.PairingCode != null ? Ui.Amber : Ui.Muted;
            _deckText.Text = host.ClientName != null ? $"Deck PC connected: {host.ClientName}"
                : host.PairingCode != null ? "A deck PC wants to pair…"
                : "Waiting for your deck PC…";

            _codeCard.Visibility = host.PairingCode != null ? Visibility.Visible : Visibility.Collapsed;
            _code.Text = host.PairingCode ?? "";
            _codeFor.Text = host.PairingDeviceName != null ? $"Requested by {host.PairingDeviceName}" : "";
            _error.Text = host.ListenError ?? "";
        }
    }

    // =====================================================================
    // Client: find host, enter code
    // =====================================================================
    public sealed class ClientConnectPage : PageBase
    {
        private readonly StackPanel _hosts = new StackPanel();
        private readonly TextBlock _searchStatus = Ui.Body("");
        private readonly TextBox _manualIp = Ui.Input("", 200);
        private readonly Border _codeCard;
        private readonly TextBox _codeBox = Ui.Input("", 140);
        private readonly TextBlock _codeError = Ui.Body("", Ui.Red);
        private readonly TextBlock _linkText;
        private readonly Ellipse _linkDot;
        private readonly Button _searchButton;
        private bool _searching;

        public ClientConnectPage(MainWindow main) : base(main)
        {
            _codeBox.FontSize = 28;
            _codeBox.MaxLength = 4;
            _codeBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) SubmitCode(); };

            _codeCard = Ui.Card(Ui.Stack(
                Ui.Heading("Enter the pairing code"),
                Ui.Body("It's shown on the game PC's HaulDeck screen."),
                Ui.Row(_codeBox, Ui.Primary("Pair", SubmitCode), Ui.Secondary("Cancel", () => Main.Client.CancelPairing())),
                _codeError));
            _codeCard.Visibility = Visibility.Collapsed;

            _searchButton = Ui.Primary("Search again", () => _ = SearchAsync());
            var linkRow = Ui.Status(out _linkText, out _linkDot);

            Content = Ui.Stack(
                Ui.Title("Find your game PC"),
                Ui.Subtitle("Make sure HaulDeck is open on the game PC and set to Host. Both PCs need to be on the same network."),
                linkRow,
                _codeCard,
                Ui.Heading("Game PCs on your network"),
                _searchStatus,
                _hosts,
                _searchButton,
                Ui.Heading("Not showing up?"),
                Ui.Body("1. On the game PC, press \"Allow HaulDeck through Windows Firewall\" on HaulDeck's screen."),
                Ui.Body("2. Make sure both PCs are on the same network. Guest Wi-Fi networks often block devices from seeing each other."),
                Ui.Body("3. Or type the address shown on the game PC's HaulDeck screen (\"This PC's address\"):"),
                Ui.Row(_manualIp, Ui.Secondary("Connect", () =>
                {
                    var ip = _manualIp.Text.Trim();
                    if (ip.Length > 0) Connect(ip, AppInfo.LanPort, ip);
                })),
                NetworkParts.FirewallHelper(main),
                NetworkParts.ConnectionPicker(main, isHost: false),
                Ui.Row(Ui.Secondary("Back", () => main.StartOver())));
        }

        protected override void OnShown()
        {
            Main.Client.StatusChanged += RefreshSoon;
            _ = SearchAsync();
        }

        protected override void OnHidden() { if (Main.Client != null) Main.Client.StatusChanged -= RefreshSoon; }

        private async System.Threading.Tasks.Task SearchAsync()
        {
            if (_searching) return;
            _searching = true;
            _searchButton.IsEnabled = false;
            _searchStatus.Text = "Searching your network (takes about 5 seconds)…";
            _hosts.Children.Clear();

            var found = await Discovery.FindHostsAsync(TimeSpan.FromSeconds(5));

            _searching = false;
            _searchButton.IsEnabled = true;
            if (found.Count == 0)
            {
                _searchStatus.Text = "No game PCs found yet. Check that HaulDeck is open on it and set to Host.";
                return;
            }
            _searchStatus.Text = "";
            foreach (var h in found)
            {
                var host = h;
                var game = string.IsNullOrEmpty(host.Game) ? "" : " · " + GameInstaller.Get(host.Game).Name;
                _hosts.Children.Add(Ui.Choice(host.Name, $"{host.Address}{game}", () => Connect(host.Address, host.Port, host.Name)));
            }
        }

        private void Connect(string address, int port, string name)
        {
            _codeError.Text = "";
            Main.Client.ConnectTo(address, port, name);
        }

        private void SubmitCode()
        {
            var code = new string(_codeBox.Text.Where(char.IsDigit).ToArray());
            if (code.Length != 4) { _codeError.Text = "The code has 4 digits."; return; }
            _codeError.Text = "";
            _codeBox.Text = "";
            Main.Client.SubmitPairingCode(code);
        }

        protected override void Refresh()
        {
            var c = Main.Client;
            if (c == null) return;

            if (c.State == LinkState.Connected && !string.IsNullOrEmpty(Settings.Current.PairToken))
            {
                Main.Continue();   // on to layouts
                return;
            }

            _linkDot.Fill = c.State switch
            {
                LinkState.Connected => Ui.Green,
                LinkState.NeedsPairingCode => Ui.Amber,
                LinkState.Failed => Ui.Red,
                LinkState.Connecting => Ui.Amber,
                _ => Ui.Muted,
            };
            _linkText.Text = c.State == LinkState.Idle ? "Pick your game PC below." : c.StatusText;

            var needsCode = c.State == LinkState.NeedsPairingCode;
            _codeCard.Visibility = needsCode ? Visibility.Visible : Visibility.Collapsed;
            if (needsCode)
            {
                if (!string.IsNullOrEmpty(c.LastPairError)) _codeError.Text = c.LastPairError;
                _codeBox.Focus();
            }
        }
    }
}
