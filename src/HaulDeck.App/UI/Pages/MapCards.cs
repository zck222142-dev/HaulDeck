using System.Linq;
using System.Windows;
using System.Windows.Controls;
using HaulDeck.Services;

namespace HaulDeck.UI.Pages
{
    /// <summary>Map mirror sections for both dashboards.</summary>
    internal static class MapCards
    {
        // ---------------- game PC ----------------

        public static UIElement Host(MainWindow main)
        {
            var s = Settings.Current;
            var area = Ui.Body("", Ui.Text);

            void ShowArea() => area.Text = s.MapWidth > 10
                ? $"Map area: {s.MapWidth}×{s.MapHeight} at ({s.MapX}, {s.MapY})"
                : "Map area: not chosen yet";
            ShowArea();

            var fps = new ComboBox { Width = 120, FontSize = 14, Padding = new Thickness(8, 6, 8, 6) };
            foreach (var f in new[] { 5, 10, 12, 15, 20, 30 }) fps.Items.Add(new ComboBoxItem { Content = $"{f} fps", Tag = f });
            fps.SelectedItem = fps.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (int)i.Tag == s.MapFps) ?? fps.Items[2];
            fps.SelectionChanged += (_, __) => { if (fps.SelectedItem is ComboBoxItem i) { s.MapFps = (int)i.Tag; s.Save(); } };

            return Ui.Stack(
                Ui.Heading("Map mirror"),
                Ui.Card(Ui.Stack(
                    Ui.Body("Shows the in-game GPS live on a screen of the deck PC. Choose the area once: start a drive, open the GPS view you want, then press the button and drag a box around it.", Ui.Text),
                    Ui.Body("Tip: set the game to Borderless (or Windowed) fullscreen. Exclusive fullscreen can show up black."),
                    area,
                    Ui.Row(
                        Ui.Primary("Choose map area", () =>
                        {
                            var oldState = main.WindowState;
                            main.WindowState = WindowState.Minimized;   // get HaulDeck out of the way of the GPS
                            var picker = new MapAreaPicker();
                            picker.ShowDialog();
                            main.WindowState = oldState;
                            main.Activate();
                            ShowArea();
                        }),
                        new TextBlock { Text = "Smoothness:", Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 6, 0) },
                        fps))));
        }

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
                Ui.Heading("Map mirror"),
                Ui.Card(Ui.Stack(
                    Ui.Body("Shows the game PC's in-game GPS full screen on one of this PC's screens. Choose the map area on the game PC first. Double-click the map or press Esc to close it.", Ui.Text),
                    Ui.Row(combo,
                        Ui.Primary("Open map", () => main.OpenMap()),
                        Ui.Secondary("Close map", () => main.CloseMap())),
                    auto)));
        }
    }
}
