using System;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using HaulDeck.Services;

namespace HaulDeck.UI.Pages
{
    /// <summary>Map sections: building the full map (game PC) and the live map (deck PC).</summary>
    internal static class MapCards
    {
        // ---------------- game PC: build the full map from the game files ----------------

        private static bool _building;
        private static string _progress = "";
        private static double _fraction;
        private static readonly StringBuilder _log = new StringBuilder();
        private static CancellationTokenSource _cancel;

        public static UIElement Host(MainWindow main)
        {
            var s = Settings.Current;
            var status = Ui.Body("", Ui.Text);
            var bar = new ProgressBar { Height = 8, Minimum = 0, Maximum = 1, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
            var logBox = new TextBox
            {
                IsReadOnly = true, Height = 160, FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 12,
                Background = Ui.Bg, Foreground = Ui.Muted, BorderBrush = Ui.Line, TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed,
            };
            Button build = null, stop = null, copy = null;

            void Show()
            {
                var game = HaulDeck.Map.FullMapBuilder.TelemetryGame(s.Game);
                var id = HaulDeck.Map.FullMap.ReadId(HaulDeck.Map.FullMap.FileFor(game));
                string current = null;
                try { if (GameInstaller.IsGameFolder(s.GameFolder)) current = HaulDeck.Map.FullMapBuilder.Fingerprint(s.GameFolder); } catch { }

                if (_building) status.Text = _progress;
                else if (id == null) status.Text = "Not built yet. Building reads the map from your game files once (it takes a while and needs a few GB of free disk space for a moment).";
                else if (current != null && id != current) status.Text = "The game files changed (an update or a new DLC) or HaulDeck has a better map reader. Build again to update the map.";
                else status.Text = "Full map built. The deck PC gets it automatically.";

                bar.Visibility = _building ? Visibility.Visible : Visibility.Collapsed;
                bar.Value = _fraction;
                logBox.Visibility = _log.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                logBox.Text = _log.ToString();
                logBox.ScrollToEnd();
                build.IsEnabled = !_building;
                build.Content = id == null ? "Build full map" : "Build again";
                stop.Visibility = _building ? Visibility.Visible : Visibility.Collapsed;
                copy.Visibility = !_building && _log.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            }

            void Later() => main.Dispatcher.BeginInvoke(new Action(Show));

            build = Ui.Primary("Build full map", async () =>
            {
                if (!GameInstaller.IsGameFolder(s.GameFolder)) { MessageBox.Show(main, "HaulDeck can't find the game folder. Choose the game again on this page.", "HaulDeck"); return; }
                _building = true;
                _log.Clear();
                _cancel = new CancellationTokenSource();
                Show();
                try
                {
                    await System.Threading.Tasks.Task.Run(() => HaulDeck.Map.FullMapBuilder.BuildAsync(
                        s.GameFolder, s.Game,
                        p => { _progress = p.Text; _fraction = p.Fraction; Later(); },
                        line => { lock (_log) _log.AppendLine(line); Later(); },
                        _cancel.Token));
                    main.Host?.AnnounceFullMap();
                }
                catch (OperationCanceledException) { _log.AppendLine("Stopped."); }
                catch (Exception ex)
                {
                    _log.AppendLine("Error: " + ex.Message);
                    Log.Write("Full map build: " + ex);
                }
                _building = false;
                Show();
            });
            stop = Ui.Secondary("Stop", () => _cancel?.Cancel());
            copy = Ui.Secondary("Copy log", () => { try { Clipboard.SetText(_log.ToString()); } catch { } });
            Show();

            return Ui.Stack(
                Ui.Heading("Full map"),
                Ui.Card(Ui.Stack(
                    Ui.Body("Reads every road and city from your own game files (including your map DLCs) so the deck PC's map is complete from the start. Uses SCS's official unpacking tool."),
                    status, bar,
                    Ui.Row(build, stop, copy),
                    logBox)));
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
