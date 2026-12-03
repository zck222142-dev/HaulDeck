using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HaulDeck.Net;
using HaulDeck.Services;

namespace HaulDeck.UI.Pages
{
    /// <summary>
    /// The dashboard frame: Home / Settings tabs, and Home's coloured panels
    /// (a big main panel on top, up to two smaller ones underneath).
    /// </summary>
    internal static class HomeParts
    {
        public static readonly SolidColorBrush TruckAccent = Ui.Amber;
        public static readonly SolidColorBrush MusicAccent = Freeze(Color.FromRgb(0x5B, 0x9B, 0xE6));
        public static readonly SolidColorBrush MapAccent = Freeze(Color.FromRgb(0xD1, 0x6B, 0xD1));
        public static readonly SolidColorBrush PhoneAccent = Freeze(Color.FromRgb(0x4C, 0xAF, 0x9A));

        private static SolidColorBrush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        /// <summary>Tab row + the content of the selected tab. All tabs are built once and kept.</summary>
        public static UIElement Tabs(int selected, params (string Name, UIElement Content)[] tabs)
        {
            var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 16) };
            var host = new Grid();
            var buttons = new List<Button>();

            void Select(int index)
            {
                for (int i = 0; i < tabs.Length; i++)
                {
                    tabs[i].Content.Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
                    var b = buttons[i];
                    b.Background = i == index ? Ui.Amber : Ui.Panel;
                    b.Foreground = i == index ? Ui.AmberDark : Ui.Text;
                    b.BorderBrush = i == index ? Ui.Amber : Ui.Line;
                }
            }

            for (int i = 0; i < tabs.Length; i++)
            {
                var index = i;
                var b = Ui.Secondary(tabs[i].Name, () => Select(index));
                b.Padding = new Thickness(22, 8, 22, 8);
                b.Margin = new Thickness(0, 0, 8, 0);
                b.MouseLeave += (_, __) => Select(CurrentIndex(tabs));
                buttons.Add(b);
                header.Children.Add(b);
                host.Children.Add(tabs[i].Content);
            }
            Select(selected);
            return Ui.Stack(header, host);
        }

        private static int CurrentIndex((string Name, UIElement Content)[] tabs)
        {
            for (int i = 0; i < tabs.Length; i++) if (tabs[i].Content.Visibility == Visibility.Visible) return i;
            return 0;
        }

        /// <summary>A panel with a coloured strip and title.</summary>
        public static Border Panel(string title, Brush accent, UIElement body, UIElement headerExtra = null)
        {
            var titleRow = new DockPanel { Margin = new Thickness(0, 0, 0, 12), LastChildFill = false };
            var t = new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = Ui.Text, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(t, Dock.Left);
            titleRow.Children.Add(t);
            if (headerExtra != null) { DockPanel.SetDock(headerExtra, Dock.Right); titleRow.Children.Add(headerExtra); }

            var inner = new StackPanel();
            inner.Children.Add(titleRow);
            inner.Children.Add(body);

            // A coloured strip along the top: an accent-coloured border with the panel inside it.
            return new Border
            {
                Background = accent, CornerRadius = new CornerRadius(12), Padding = new Thickness(0, 4, 0, 0),
                Margin = new Thickness(0, 0, 0, 12),
                Child = new Border
                {
                    Background = Ui.Panel, BorderBrush = Ui.Line, BorderThickness = new Thickness(1, 0, 1, 1),
                    CornerRadius = new CornerRadius(0, 0, 12, 12), Padding = new Thickness(20, 14, 20, 20), Child = inner,
                },
            };
        }

        /// <summary>Main panel on top; underneath, the two others side by side (or one full width, or none).</summary>
        public static UIElement Arrange(UIElement top, UIElement left, UIElement right)
        {
            var stack = new StackPanel();
            stack.Children.Add(top);
            var bottom = new[] { left, right }.Where(x => x != null).ToList();
            if (bottom.Count == 1) stack.Children.Add(bottom[0]);
            else if (bottom.Count == 2)
            {
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(bottom[0], 0);
                Grid.SetColumn(bottom[1], 2);
                g.Children.Add(bottom[0]);
                g.Children.Add(bottom[1]);
                stack.Children.Add(g);
            }
            return stack;
        }

        /// <summary>Small round-cornered button used inside panels.</summary>
        public static Button Small(string text, Action click, double width = double.NaN)
        {
            var b = Ui.Secondary(text, click);
            b.Padding = new Thickness(12, 8, 12, 8);
            b.FontSize = 14;
            b.Margin = new Thickness(0, 0, 8, 8);
            if (!double.IsNaN(width)) b.Width = width;
            return b;
        }

        public static WrapPanel Wrap(params UIElement[] items)
        {
            var w = new WrapPanel();
            foreach (var i in items) if (i != null) w.Children.Add(i);
            return w;
        }

        // ================= Music panel (deck PC) =================

        public sealed class MusicPanel
        {
            public readonly Border Element;
            private readonly TextBlock _now = new TextBlock { FontSize = 15, Foreground = Ui.Text, Margin = new Thickness(0, 0, 0, 10), TextWrapping = TextWrapping.Wrap };
            private readonly ComboBox _apps = new ComboBox { MinWidth = 200, FontSize = 14, Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 8, 8) };

            public MusicPanel(MainWindow main)
            {
                var s = Settings.Current;
                FillApps();
                _apps.SelectionChanged += (_, __) =>
                {
                    var tag = (_apps.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
                    if (tag == (s.VolumeApp ?? "")) return;
                    s.VolumeApp = tag;
                    s.Save();
                    main.Client?.PushLayout();
                    Refresh();
                };

                Button Key(string text, string action, double w = 64) => Small(text, () => { PcExtras.HandleKey(action); Refresh(); }, w);

                var body = Ui.Stack(
                    _now,
                    Wrap(Key("⏮", "pc_prev"), Key("⏯", "pc_play_pause", 80), Key("⏭", "pc_next")),
                    Wrap(new TextBlock { Text = "App", Foreground = Ui.Muted, Width = 44, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 8) },
                         Key("−", "pc_app_vol_down", 48), Key("+", "pc_app_vol_up", 48), Key("Mute", "pc_app_mute", 70)),
                    Wrap(new TextBlock { Text = "PC", Foreground = Ui.Muted, Width = 44, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 8) },
                         Key("−", "pc_sys_vol_down", 48), Key("+", "pc_sys_vol_up", 48), Key("Mute", "pc_sys_mute", 70)),
                    Wrap(_apps, Small("Refresh", () => { FillApps(); Refresh(); })));

                Element = Panel("Music", MusicAccent, body);
                Refresh();
            }

            private void FillApps()
            {
                var s = Settings.Current;
                _apps.Items.Clear();
                _apps.Items.Add(new ComboBoxItem { Content = "Choose the music app…", Tag = "" });
                var apps = PcExtras.ListApps();
                foreach (var a in apps) _apps.Items.Add(new ComboBoxItem { Content = a.DisplayName, Tag = a.ProcessName });
                if (!string.IsNullOrEmpty(s.VolumeApp) && apps.All(a => !string.Equals(a.ProcessName, s.VolumeApp, StringComparison.OrdinalIgnoreCase)))
                    _apps.Items.Add(new ComboBoxItem { Content = s.VolumeApp + " (not playing)", Tag = s.VolumeApp });
                _apps.SelectedItem = _apps.Items.Cast<ComboBoxItem>()
                    .FirstOrDefault(i => string.Equals((string)i.Tag, s.VolumeApp, StringComparison.OrdinalIgnoreCase)) ?? _apps.Items[0];
            }

            public void Refresh()
            {
                var app = Settings.Current.VolumeApp;
                if (string.IsNullOrEmpty(app)) { _now.Text = "Pick the app your music plays in (a browser, a music player…) to control its volume."; return; }
                var v = PcExtras.GetAppVolume(app);
                _now.Text = v.HasValue ? $"{app}: {v}%" : $"{app}: not playing right now";
            }
        }

        // ================= Map panel (deck PC) =================

        public sealed class MapPanel
        {
            public readonly Border Element;
            private readonly TextBlock _status = new TextBlock { FontSize = 14, Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
            private readonly MainWindow _main;

            public MapPanel(MainWindow main)
            {
                _main = main;
                var s = Settings.Current;
                var monitors = Monitors.List();
                var combo = new ComboBox { MinWidth = 220, FontSize = 14, Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 8, 8) };
                foreach (var m in monitors) combo.Items.Add(new ComboBoxItem { Content = m.Label, Tag = m.Name });
                combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == s.MapMonitor) ?? combo.Items.Cast<ComboBoxItem>().LastOrDefault();
                combo.SelectionChanged += (_, __) => { if (combo.SelectedItem is ComboBoxItem i) { s.MapMonitor = (string)i.Tag; s.Save(); } };

                var open = Ui.Primary("Open map", () => main.OpenMap());
                open.Padding = new Thickness(18, 8, 18, 8);
                open.Margin = new Thickness(0, 0, 8, 8);

                Element = Panel("Map", MapAccent, Ui.Stack(
                    _status,
                    Wrap(open, Small("Close map", () => main.CloseMap())),
                    new TextBlock { Text = "Show it on", Foreground = Ui.Muted, Margin = new Thickness(0, 4, 0, 4) },
                    combo));
                Refresh();
            }

            public void Refresh()
            {
                var c = _main.Client;
                var game = c?.LastState?.Game;
                var parts = new List<string>();
                if (!string.IsNullOrEmpty(c?.FullMapStatus) && c.FullMapStatus != "Full map ready") parts.Add(c.FullMapStatus);
                else if (!string.IsNullOrEmpty(game) && HaulCore.Map.FullMap.ReadId(HaulCore.Map.FullMap.FileFor(game)) != null) parts.Add("Full map ready.");
                else parts.Add("Shows the roads you've driven. Build the full map on the game PC to see every road.");
                parts.Add(_main.MapOpen ? "The map is open." : "");
                _status.Text = string.Join(" ", parts.Where(p => p != ""));
            }
        }

        // ================= Phone (both PCs, in Settings) =================

        public static UIElement PhoneSection(MainWindow main)
        {
            var s = Settings.Current;
            var info = Ui.Body("", Ui.Text);
            var code = new TextBlock { FontSize = 30, FontWeight = FontWeights.Bold, Foreground = Ui.Amber, Margin = new Thickness(0, 0, 0, 8) };
            var qr = new Image { Width = 180, Height = 180, Margin = new Thickness(0, 0, 24, 0), VerticalAlignment = VerticalAlignment.Top };
            RenderOptions.SetBitmapScalingMode(qr, BitmapScalingMode.NearestNeighbor);
            var enable = Ui.Check("Let phones on this network use HaulDeck as a deck", s.PhoneEnabled);
            var connected = Ui.Body("");
            var details = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            DockPanel.SetDock(qr, Dock.Left);
            details.Children.Add(qr);
            details.Children.Add(Ui.Stack(info, code));

            void Show()
            {
                var p = main.Phone;
                if (!s.PhoneEnabled || !p.Running)
                {
                    info.Text = s.PhoneEnabled ? "The phone page couldn't start (is port 47805 in use?)." : "Turned off.";
                    code.Visibility = Visibility.Collapsed;
                    qr.Visibility = Visibility.Collapsed;
                    connected.Text = "";
                    return;
                }
                var url = p.PairingUrl();
                qr.Source = url == null ? null : QrImage(url);
                qr.Visibility = url == null ? Visibility.Collapsed : Visibility.Visible;
                var others = PhoneServer.Urls();
                info.Text = "Scan this with your phone's camera (the phone must be on the same Wi-Fi). It opens HaulDeck and pairs straight away.\n\n" +
                            "Or open " + (others.Count > 0 ? string.Join("  or  ", others) : "this PC's address on port 47805") + " and type this code:";
                code.Text = p.PairingCode;
                code.Visibility = Visibility.Visible;
                connected.Text = $"Phones connected: {p.Connected}. Tip: \"Add to Home Screen\" in the phone's browser makes it open like an app, and the ☀ button keeps the phone screen on.";
            }

            enable.Click += (_, __) =>
            {
                s.PhoneEnabled = enable.IsChecked == true;
                s.Save();
                main.StartPhone();
                if (s.PhoneEnabled && !Firewall.RuleExists()) Firewall.AddRule();   // the phone has to reach this PC (asks for admin)
                Show();
            };
            main.Phone.StatusChanged += () => main.Dispatcher.BeginInvoke(new Action(Show));
            Show();

            return Ui.Stack(
                Ui.Heading("Phone as a deck (preview)"),
                Ui.Card(Ui.Stack(
                    Ui.Body("Use your phone's screen as extra deck buttons, music controls and presets. Works on this PC whether it's the game PC or the deck PC."),
                    enable, details, connected,
                    Ui.Row(Ui.Secondary("New code", () => { main.Phone.NewPairingCode(); Show(); }),
                           Ui.Secondary("Forget paired phones", () => { main.Phone.ForgetPhones(); Show(); })))));
        }

        /// <summary>A QR code picture (black on white, with the light border QR readers need).</summary>
        public static ImageSource QrImage(string text)
        {
            bool[,] grid;
            try { grid = QrCode.Encode(text); } catch { return null; }
            int n = grid.GetLength(0), quiet = 4, size = n + quiet * 2;
            var dark = new GeometryGroup { FillRule = FillRule.Nonzero };
            for (int r = 0; r < n; r++)
                for (int c = 0; c < n; c++)
                    if (grid[r, c]) dark.Children.Add(new RectangleGeometry(new Rect(c + quiet, r + quiet, 1, 1)));
            var drawing = new DrawingGroup();
            drawing.Children.Add(new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0, 0, size, size))));
            drawing.Children.Add(new GeometryDrawing(Brushes.Black, null, dark));
            drawing.Freeze();
            var img = new DrawingImage(drawing);
            img.Freeze();
            return img;
        }
    }
}
