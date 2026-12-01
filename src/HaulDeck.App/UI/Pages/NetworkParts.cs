using System.Linq;
using System.Windows;
using System.Windows.Controls;
using HaulDeck.Net;
using HaulDeck.Services;

namespace HaulDeck.UI.Pages
{
    /// <summary>"Network connection" picker (Wi-Fi / wired / automatic) and the firewall helper.</summary>
    internal static class NetworkParts
    {
        public static UIElement ConnectionPicker(MainWindow main, bool isHost)
        {
            var adapters = NetworkAdapters.List();
            var combo = new ComboBox { Width = 420, FontSize = 14, Padding = new Thickness(8, 6, 8, 6), HorizontalAlignment = HorizontalAlignment.Left };
            combo.Items.Add(new ComboBoxItem { Content = "Automatic (use every connection)", Tag = "" });
            foreach (var a in adapters)
                combo.Items.Add(new ComboBoxItem { Content = a.Label, Tag = a.Id });

            var current = Settings.Current.NetworkAdapterId ?? "";
            combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == current) ?? combo.Items[0];

            combo.SelectionChanged += (_, __) =>
            {
                var id = (combo.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
                if (id == (Settings.Current.NetworkAdapterId ?? "")) return;
                Settings.Current.NetworkAdapterId = id;
                Settings.Current.Save();
                main.RestartNetworking();
            };

            var addresses = NetworkAdapters.InUse();
            var addressText = addresses.Count == 0
                ? "This PC doesn't seem to be connected to a network."
                : "This PC's address: " + string.Join(",  ", addresses.Select(a => $"{a.Address} ({a.Kind})"));

            return Ui.Stack(
                Ui.Heading("Network connection"),
                Ui.Card(Ui.Stack(
                    Ui.Body(isHost
                        ? "Choose which connection the deck PC should reach this PC on: Wi-Fi or wired. Automatic works for most setups."
                        : "Choose which connection to use to reach the game PC: Wi-Fi or wired. Automatic works for most setups.", Ui.Text),
                    combo,
                    Ui.Body(addressText))));
        }

        public static UIElement FirewallHelper(MainWindow main)
        {
            var status = Ui.Body("");
            var button = Ui.Secondary("Allow HaulDeck through Windows Firewall", null);

            void Update()
            {
                var ok = Firewall.RuleExists();
                status.Text = ok
                    ? "Windows Firewall: HaulDeck is allowed."
                    : "If the other PC can't find this one, Windows Firewall is the usual cause. This adds a rule for HaulDeck (you'll see one admin prompt).";
                status.Foreground = ok ? Ui.Green : Ui.Muted;
                button.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
            }

            button.Click += (_, __) =>
            {
                if (!Firewall.AddRule())
                    MessageBox.Show(main, "The firewall rule wasn't added. Try again and choose Yes on the Windows prompt.", "HaulDeck");
                Update();
            };
            Update();

            return Ui.Card(Ui.Stack(status, button));
        }
    }
}
