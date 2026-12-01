using System.Linq;
using System.Windows;
using System.Windows.Controls;
using HaulDeck.Services;

namespace HaulDeck.UI.Pages
{
    /// <summary>"Music & PC" section on the deck PC: which app the volume dial controls, plus music keys.</summary>
    internal static class ExtrasCard
    {
        public static UIElement Create(MainWindow main)
        {
            var s = Settings.Current;
            var combo = new ComboBox { Width = 360, FontSize = 14, Padding = new Thickness(8, 6, 8, 6), HorizontalAlignment = HorizontalAlignment.Left };
            var status = Ui.Body("");

            void Fill()
            {
                combo.Items.Clear();
                combo.Items.Add(new ComboBoxItem { Content = "None", Tag = "" });
                var apps = PcExtras.ListApps();
                foreach (var a in apps)
                    combo.Items.Add(new ComboBoxItem { Content = $"{a.DisplayName}  ({a.Volume}%{(a.Muted ? ", muted" : "")})", Tag = a.ProcessName });
                if (!string.IsNullOrEmpty(s.VolumeApp) && apps.All(a => !string.Equals(a.ProcessName, s.VolumeApp, System.StringComparison.OrdinalIgnoreCase)))
                    combo.Items.Add(new ComboBoxItem { Content = $"{s.VolumeApp}  (not playing right now)", Tag = s.VolumeApp });
                combo.SelectedItem = combo.Items.Cast<ComboBoxItem>()
                    .FirstOrDefault(i => string.Equals((string)i.Tag, s.VolumeApp, System.StringComparison.OrdinalIgnoreCase)) ?? combo.Items[0];
                status.Text = apps.Count == 0 ? "No apps are playing sound right now. Start your music, then press Refresh." : "";
            }

            Fill();
            combo.SelectionChanged += (_, __) =>
            {
                var tag = (combo.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
                if (tag == (s.VolumeApp ?? "")) return;
                s.VolumeApp = tag;
                s.Save();
                main.Client?.PushLayout();
            };

            var dials = Ui.Check("Put volume dials on my HaulDeck Layout page (app volume and PC volume)", s.ShowPcDials);
            dials.Click += (_, __) => { s.ShowPcDials = dials.IsChecked == true; s.Save(); main.Client?.PushLayout(); };

            return Ui.Stack(
                Ui.Heading("Music & PC"),
                Ui.Card(Ui.Stack(
                    Ui.Body("Control this PC from the deck: one app's volume (for example music in your browser), PC volume and media keys. Works with any browser or music app.", Ui.Text),
                    Ui.Body("App for the volume dial and the App Volume / App Mute keys:"),
                    Ui.Row(combo, Ui.Secondary("Refresh", Fill)),
                    status,
                    dials,
                    Ui.Body(s.DeckBrand == "elgato"
                        ? "Want it on its own dial? On a Stream Deck +, drag HaulDeck → \"Dial\" onto a dial and pick \"App volume\". Turn for volume, press to mute."
                        : "Want it on its own dial? In the Loupedeck app, drag HaulDeck - Music & PC → \"Music volume\" onto any dial. Turn for volume, press to mute. (Reinstall the deck plugin first if you don't see it.)"),
                    Ui.Row(Ui.Secondary("Add music keys to my deck", () =>
                    {
                        // Switch to a custom layout that keeps the current keys and adds the music keys.
                        var keep = Catalog.ActionsForCurrentLayout().ToList();
                        foreach (var k in Catalog.MusicKeys) if (!keep.Contains(k)) keep.Add(k);
                        s.CustomActions = keep;
                        s.Layout = "custom";
                        s.Save();
                        main.Client?.PushLayout();
                        MessageBox.Show(main, "Added Play / Pause, Previous, Next and App Mute to your layout (now a Custom layout).", "HaulDeck");
                        main.Continue();
                    })))));
        }
    }
}
