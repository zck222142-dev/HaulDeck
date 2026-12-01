using System.Linq;
using System.Windows;
using System.Windows.Controls;
using HaulDeck.Services;

namespace HaulDeck.UI.Pages
{
    /// <summary>Live map section on the deck PC dashboard.</summary>
    internal static class MapCards
    {
        // ---------------- deck PC ----------------

        public static UIElement Client(MainWindow main)
        {
            var s = Settings.Current;
            var monitors = Monitors.List();
            var combo = new ComboBox { Width = 320, FontSize = 14, Padding = new Thickness(8, 6, 8, 6) };
            foreach (var m in monitors) combo.Items.Add(new ComboBoxItem { Content = m.Label, Tag = m.Name });
            combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == s.MapMonitor)
                                 ?? combo.Items.Cast<ComboBoxItem>().LastOrDefault();   // usually the second screen
            combo.SelectionChanged += (_, __) => { if (combo.SelectedItem is ComboBoxItem i) { s.MapMonitor = (string)i.Tag; s.Save(); } };

            var auto = Ui.Check("Open the map automatically when the game PC connects", s.MapAutoOpen);
            auto.Click += (_, __) => { s.MapAutoOpen = auto.IsChecked == true; s.Save(); };

            return Ui.Stack(
                Ui.Heading("Live map"),
                Ui.Card(Ui.Stack(
                    Ui.Body("A map on this PC that follows your truck. It learns as you drive: every road you drive gets drawn and saved, and cities appear as you pick up and deliver jobs. Drag to move, scroll or pinch to zoom.", Ui.Text),
                    Ui.Row(combo,
                        Ui.Primary("Open map", () => main.OpenMap()),
                        Ui.Secondary("Close map", () => main.CloseMap())),
                    auto,
                    Ui.Row(Ui.Secondary("Start the map over…", () =>
                    {
                        var game = main.Client?.LastState?.Game;
                        if (string.IsNullOrEmpty(game)) { MessageBox.Show(main, "Start the game first, so HaulDeck knows which game's map to clear.", "HaulDeck"); return; }
                        if (MessageBox.Show(main, "Forget every road and city learned for this game?", "HaulDeck", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                            HaulDeck.Map.MapStore.For(game).Clear();
                    })))));
        }
    }
}
