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
                    status.Text = "Not installed yet. Press Install: it downloads the deck plugin and adds it to the Loupedeck software.";
                else if (s.DeckPluginVersion != current)
                    status.Text = $"Installed from {s.DeckPluginVersion}. HaulDeck is now {current}: press Reinstall to update the deck plugin too.";
                else
                    status.Text = $"Installed (version {current}).";
            }

            Button advanced = null;

            async System.Threading.Tasks.Task Run(Func<Action<string>, System.Threading.Tasks.Task<DeckPluginBuilder.Result>> job, bool isDownload)
            {
                build.IsEnabled = false;
                advanced.IsEnabled = false;
                extra.Children.Clear();
                log.Visibility = Visibility.Visible;
                log.Clear();
                void Append(string line) => main.Dispatcher.BeginInvoke(new Action(() =>
                {
                    log.AppendText(line + Environment.NewLine);
                    log.ScrollToEnd();
                }));

                var result = await job(Append);

                build.IsEnabled = true;
                advanced.IsEnabled = true;
                build.Content = "Reinstall deck plugin";
                ShowStatus();
                status.Foreground = Ui.Text;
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
                        status.Text = "Building on this PC needs the free .NET 8 SDK from Microsoft. Install it, then press the button again.";
                        status.Foreground = Ui.Amber;
                        extra.Children.Add(Ui.Row(Ui.Secondary("Download .NET 8 SDK", () =>
                            Process.Start(new ProcessStartInfo(DeckPluginBuilder.DotnetDownloadUrl) { UseShellExecute = true }))));
                        break;
                    case DeckPluginBuilder.Result.NeedsLoupedeck:
                        status.Text = "Install the Loupedeck software first, then press the button again.";
                        status.Foreground = Ui.Amber;
                        break;
                    default:
                        if (isDownload)
                        {
                            status.Text = "There's no ready-made deck plugin for this version yet. You can build it on this PC instead (needs the free .NET 8 SDK).";
                            status.Foreground = Ui.Amber;
                            extra.Children.Add(Ui.Row(Ui.Primary("Build on this PC", () => _ = Run(DeckPluginBuilder.BuildAndInstallAsync, false))));
                        }
                        else
                        {
                            status.Text = "The build didn't work. Copy the log and send it to the developer.";
                            status.Foreground = Ui.Red;
                            extra.Children.Add(CopyButton(log));
                        }
                        break;
                }
            }

            build = Ui.Primary(string.IsNullOrEmpty(s.DeckPluginVersion) ? "Install deck plugin" : "Reinstall deck plugin",
                () => _ = Run(DeckPluginBuilder.DownloadAndInstallAsync, true));
            advanced = Ui.Secondary("Build on this PC (advanced)", () => _ = Run(DeckPluginBuilder.BuildAndInstallAsync, false));

            ShowStatus();
            return Ui.Stack(
                Ui.Heading("Deck plugin"),
                Ui.Card(Ui.Stack(
                    Ui.Body("This puts the HaulDeck buttons in your Loupedeck software (Razer Stream Controller and Loupedeck decks)."),
                    status,
                    Ui.Row(build, advanced),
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
