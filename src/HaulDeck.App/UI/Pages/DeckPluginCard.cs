using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HaulDeck.Services;

namespace HaulDeck.UI.Pages
{
    /// <summary>"Deck plugin" section on the deck PC: one button builds and installs it.</summary>
    internal static class DeckPluginCard
    {
        public static UIElement Create(MainWindow main)
        {
            var s = Settings.Current;
            var current = AppInfo.Version.ToString(3);
            var status = Ui.Body("", Ui.Text);
            var extra = new StackPanel();
            var log = new TextBox
            {
                IsReadOnly = true, Height = 220, FontFamily = new FontFamily("Consolas"), FontSize = 12,
                Background = Ui.Bg, Foreground = Ui.Muted, BorderBrush = Ui.Line, TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 12, 0, 0),
                Visibility = Visibility.Collapsed,
            };
            Button build = null;

            void ShowStatus()
            {
                if (string.IsNullOrEmpty(s.DeckPluginVersion))
                    status.Text = "Not installed yet. Press the button to build it and add it to the Loupedeck software. It takes a minute or two.";
                else if (s.DeckPluginVersion != current)
                    status.Text = $"Installed from {s.DeckPluginVersion}. HaulDeck is now {current}: rebuild to update the deck plugin too.";
                else
                    status.Text = $"Installed (version {current}).";
            }

            build = Ui.Primary(string.IsNullOrEmpty(s.DeckPluginVersion) ? "Build & install deck plugin" : "Rebuild deck plugin", async () =>
            {
                build.IsEnabled = false;
                extra.Children.Clear();
                log.Visibility = Visibility.Visible;
                log.Clear();
                void Append(string line) => main.Dispatcher.BeginInvoke(new Action(() =>
                {
                    log.AppendText(line + Environment.NewLine);
                    log.ScrollToEnd();
                }));

                var result = await DeckPluginBuilder.BuildAndInstallAsync(Append);

                build.IsEnabled = true;
                build.Content = "Rebuild deck plugin";
                ShowStatus();
                switch (result)
                {
                    case DeckPluginBuilder.Result.Ok:
                        status.Text = "Installed! Loupedeck restarts by itself. Drag \"HaulDeck Layout\" onto one key: pressing it opens your whole layout.";
                        status.Foreground = Ui.Green;
                        break;
                    case DeckPluginBuilder.Result.OkWithoutHold:
                        status.Text = "Installed, but without press-and-hold (keys tap only). Send the log to the developer so hold can be fixed.";
                        status.Foreground = Ui.Amber;
                        extra.Children.Add(CopyButton(log));
                        break;
                    case DeckPluginBuilder.Result.NeedsDotnet:
                        status.Text = "One thing is missing: the free .NET 8 SDK from Microsoft. Install it, then press the button again.";
                        status.Foreground = Ui.Amber;
                        extra.Children.Add(Ui.Row(Ui.Secondary("Download .NET 8 SDK", () =>
                            Process.Start(new ProcessStartInfo(DeckPluginBuilder.DotnetDownloadUrl) { UseShellExecute = true }))));
                        break;
                    case DeckPluginBuilder.Result.NeedsLoupedeck:
                        status.Text = "Install the Loupedeck software first, then press the button again.";
                        status.Foreground = Ui.Amber;
                        break;
                    default:
                        status.Text = "The build didn't work. Copy the log and send it to the developer.";
                        status.Foreground = Ui.Red;
                        extra.Children.Add(CopyButton(log));
                        break;
                }
            });

            ShowStatus();
            return Ui.Stack(
                Ui.Heading("Deck plugin"),
                Ui.Card(Ui.Stack(
                    Ui.Body("This puts the HaulDeck buttons in your Loupedeck software. It's built on this PC because it needs files from the Loupedeck app."),
                    status,
                    build,
                    extra,
                    log,
                    Ui.Row(Ui.Secondary("Keyboard acting weird? Release stuck Ctrl/Alt/Shift", () =>
                        DeckPluginBuilder.ReleaseModifierKeys())))));
        }

        private static UIElement CopyButton(TextBox log) =>
            Ui.Row(Ui.Secondary("Copy log", () =>
            {
                try { Clipboard.SetText(log.Text); } catch { }
            }));
    }
}
