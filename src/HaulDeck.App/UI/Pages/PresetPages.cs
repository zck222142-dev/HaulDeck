using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace HaulDeck.UI.Pages
{
    // =====================================================================
    // List of presets
    // =====================================================================
    public sealed class PresetsPage : PageBase
    {
        private readonly StackPanel _list = new StackPanel();
        private readonly Dictionary<string, Button> _runButtons = new Dictionary<string, Button>();

        public PresetsPage(MainWindow main, string notice = null) : base(main)
        {
            var templates = new WrapPanel();
            foreach (var t in PresetLibrary.Templates())
            {
                var template = t;
                var b = Ui.Secondary((template.IsDial ? "◎ " : "") + template.Name, () => Navigate(new PresetEditorPage(Main, template, isNew: true)));
                b.Margin = new Thickness(0, 0, 10, 10);
                templates.Children.Add(b);
            }

            Content = Ui.Stack(
                Ui.Title("Presets"),
                Ui.Subtitle("Your own routines: chains of taps, holds and waits. Each preset becomes a key or a dial on your deck."),
                string.IsNullOrEmpty(notice) ? null : Ui.Card(Ui.Body(notice, Ui.Green)),
                Ui.Row(Ui.Primary("New preset", () => Navigate(new PresetEditorPage(Main, new Preset(), isNew: true))),
                       Ui.Secondary("Back", () => Main.Continue())),
                Ui.Heading("Start from a template"),
                templates,
                Ui.Heading("Your presets"),
                _list);
            BuildList();
        }

        private void BuildList()
        {
            _list.Children.Clear();
            _runButtons.Clear();
            var presets = Settings.Current.Presets;
            if (presets.Count == 0)
            {
                _list.Children.Add(Ui.Body("No presets yet. Make one, or start from a template above."));
                return;
            }

            foreach (var p in presets.ToList())
            {
                var preset = p;
                var what = preset.IsDial ? "Dial" : preset.Repeat ? "Key · repeats until pressed again" : "Key";
                var where = preset.Slot > 0 ? $" · On the deck: \"{(preset.IsDial ? "Preset dial" : "Preset key")} {preset.Slot}\"" : "";
                var onDeck = preset.ShowOnDeck ? " · on HaulDeck Layout page" : "";

                var buttons = new List<UIElement>
                {
                    Ui.Secondary("Edit", () => Navigate(new PresetEditorPage(Main, preset.Clone(), isNew: false))),
                };
                if (!preset.IsDial)
                {
                    var run = Ui.Secondary("Test", () => Main.Client?.Presets.Trigger(preset.Id));
                    _runButtons[preset.Id] = run;
                    buttons.Add(run);
                }
                buttons.Add(Ui.Secondary("Delete", () =>
                {
                    if (MessageBox.Show(Main, $"Delete \"{preset.Name}\"?", "HaulDeck", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                    Settings.Current.Presets.RemoveAll(x => x.Id == preset.Id);
                    Settings.Current.Save();
                    Main.Client?.PushLayout();
                    BuildList();
                }));

                _list.Children.Add(Ui.Card(Ui.Stack(
                    new TextBlock { Text = preset.Name, FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = Ui.Text },
                    Ui.Body(what + where + onDeck),
                    Ui.Row(buttons.ToArray()))));
            }
            Refresh();
        }

        protected override void OnShown() { if (Main.Client != null) Main.Client.StatusChanged += RefreshSoon; }
        protected override void OnHidden() { if (Main.Client != null) Main.Client.StatusChanged -= RefreshSoon; }

        protected override void Refresh()
        {
            var runner = Main.Client?.Presets;
            foreach (var kv in _runButtons)
            {
                var running = runner != null && runner.IsRunning(kv.Key);
                kv.Value.Content = running ? "Stop" : "Test";
                kv.Value.BorderBrush = running ? Ui.Green : Ui.Line;
            }
        }
    }

    // =====================================================================
    // Editor
    // =====================================================================
    public sealed class PresetEditorPage : PageBase
    {
        private readonly Preset _p;
        private readonly bool _isNew;
        private readonly TextBox _name;
        private readonly StackPanel _body = new StackPanel();
        private readonly TextBlock _error = Ui.Body("", Ui.Red);

        public PresetEditorPage(MainWindow main, Preset working, bool isNew) : base(main)
        {
            _p = working;
            _isNew = isNew;
            if (isNew) _p.Id = Guid.NewGuid().ToString("N").Substring(0, 10);   // templates get their own id

            _name = Ui.Input(_p.Name, 360);
            _name.TextChanged += (_, __) => _p.Name = _name.Text;

            Content = Ui.Stack(
                Ui.Title(isNew ? "New preset" : "Edit preset"),
                Ui.Subtitle("Steps run from top to bottom. Use \"Press down\" + \"Release\" to hold several controls at once."),
                Ui.Body("Name (shown on the key)", Ui.Text),
                _name,
                _body,
                _error,
                Ui.Row(
                    Ui.Primary(isNew ? "Create" : "Save", Save),
                    Ui.Secondary("Cancel", () => Navigate(new PresetsPage(Main)))));
            Rebuild();
        }

        private void Rebuild()
        {
            _body.Children.Clear();

            // Key or dial
            var keyBtn = Ui.Secondary("Key", () => { _p.Kind = "button"; Rebuild(); });
            var dialBtn = Ui.Secondary("Dial", () => { _p.Kind = "dial"; Rebuild(); });
            (_p.IsDial ? dialBtn : keyBtn).BorderBrush = Ui.Amber;
            (_p.IsDial ? dialBtn : keyBtn).BorderThickness = new Thickness(2);
            _body.Children.Add(Ui.Heading("Type"));
            _body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { keyBtn, Spacer(), dialBtn } });

            if (!_p.IsDial)
            {
                var repeat = Ui.Check("Repeat until pressed again (a routine you turn on and off, like a siren)", _p.Repeat);
                repeat.Click += (_, __) => _p.Repeat = repeat.IsChecked == true;
                _body.Children.Add(Ui.Heading("Options"));
                _body.Children.Add(repeat);
            }
            else
            {
                _body.Children.Add(Ui.Heading("Options"));
            }

            var show = Ui.Check("Put it on my HaulDeck Layout page", _p.ShowOnDeck);
            show.Click += (_, __) => _p.ShowOnDeck = show.IsChecked == true;
            _body.Children.Add(show);

            if (_p.IsDial)
            {
                _body.Children.Add(StepList("When turned right (each click)", _p.Right));
                _body.Children.Add(StepList("When turned left (each click)", _p.Left));
                _body.Children.Add(StepList("When pressed", _p.Press));
            }
            else
            {
                _body.Children.Add(StepList(_p.Repeat ? "Steps (repeated)" : "Steps", _p.Steps));
            }
        }

        private static UIElement Spacer() => new Border { Width = 10 };

        // ---------------- step list ----------------

        private UIElement StepList(string title, List<PresetStep> steps)
        {
            var panel = new StackPanel();
            panel.Children.Add(Ui.Heading(title));

            if (steps.Count == 0)
                panel.Children.Add(Ui.Body("No steps yet."));

            for (int i = 0; i < steps.Count; i++)
                panel.Children.Add(StepRow(steps, i));

            panel.Children.Add(Ui.Row(
                Ui.Secondary("+ Add step", () =>
                {
                    var last = steps.LastOrDefault();
                    steps.Add(new PresetStep { Kind = StepKind.Tap, Action = last?.Action ?? "horn", Ms = 400 });
                    Rebuild();
                })));
            return panel;
        }

        private UIElement StepRow(List<PresetStep> steps, int index)
        {
            var step = steps[index];
            var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };

            row.Children.Add(new TextBlock { Text = $"{index + 1}.", Foreground = Ui.Muted, FontSize = 14, Width = 26, VerticalAlignment = VerticalAlignment.Center });

            // What to do
            var kind = Combo(150,
                (StepKind.Tap.ToString(), "Tap"),
                (StepKind.Hold.ToString(), "Hold for…"),
                (StepKind.Down.ToString(), "Press down"),
                (StepKind.Up.ToString(), "Release"),
                (StepKind.Wait.ToString(), "Wait"));
            Select(kind, step.Kind.ToString());
            kind.SelectionChanged += (_, __) =>
            {
                if (Enum.TryParse<StepKind>(TagOf(kind), out var k)) { step.Kind = k; Rebuild(); }
            };
            row.Children.Add(kind);

            // Which control
            if (step.Kind != StepKind.Wait)
            {
                var actions = Combo(190, Catalog.All.Select(a => (a.Id, a.Label)).ToArray());
                Select(actions, step.Action);
                actions.SelectionChanged += (_, __) => step.Action = TagOf(actions) ?? step.Action;
                row.Children.Add(actions);
            }

            // How long
            if (step.Kind == StepKind.Hold || step.Kind == StepKind.Wait)
            {
                var ms = Ui.Input(step.Ms.ToString(), 80);
                ms.Margin = new Thickness(0, 0, 6, 0);
                ms.Padding = new Thickness(6, 5, 6, 5);
                ms.TextChanged += (_, __) => { if (int.TryParse(ms.Text, out var v)) step.Ms = Math.Clamp(v, 20, 60000); };
                row.Children.Add(ms);
                row.Children.Add(new TextBlock { Text = "ms", Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            }

            // Only if…
            var condItems = new List<(string, string)> { ("", "Always") };
            foreach (var c in PresetLibrary.Conditions)
            {
                condItems.Add((c.Flag + ":on", $"Only if {c.Label.ToLowerInvariant()} is on"));
                condItems.Add((c.Flag + ":off", $"Only if {c.Label.ToLowerInvariant()} is off"));
            }
            var cond = Combo(230, condItems.ToArray());
            Select(cond, step.Condition ?? "");
            cond.SelectionChanged += (_, __) => step.Condition = TagOf(cond) ?? "";
            row.Children.Add(cond);

            // Move / delete
            row.Children.Add(Small("▲", () => { if (index > 0) { (steps[index - 1], steps[index]) = (steps[index], steps[index - 1]); Rebuild(); } }));
            row.Children.Add(Small("▼", () => { if (index < steps.Count - 1) { (steps[index + 1], steps[index]) = (steps[index], steps[index + 1]); Rebuild(); } }));
            row.Children.Add(Small("✕", () => { steps.RemoveAt(index); Rebuild(); }));
            return row;
        }

        private static ComboBox Combo(double width, params (string tag, string text)[] items)
        {
            var c = new ComboBox { Width = width, Margin = new Thickness(0, 0, 6, 0), FontSize = 13, Padding = new Thickness(6, 4, 6, 4), VerticalAlignment = VerticalAlignment.Center };
            foreach (var (tag, text) in items) c.Items.Add(new ComboBoxItem { Content = text, Tag = tag });
            return c;
        }

        private static void Select(ComboBox c, string tag)
        {
            c.SelectedItem = c.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == tag) ?? c.Items[0];
        }

        private static string TagOf(ComboBox c) => (c.SelectedItem as ComboBoxItem)?.Tag as string;

        private static Button Small(string text, Action onClick)
        {
            var b = Ui.Secondary(text, onClick);
            b.Padding = new Thickness(10, 4, 10, 4);
            b.Margin = new Thickness(0, 0, 4, 0);
            b.FontSize = 12;
            return b;
        }

        // ---------------- save ----------------

        private void Save()
        {
            _p.Name = (_name.Text ?? "").Trim();
            if (_p.Name.Length == 0) { _error.Text = "Give the preset a name."; return; }
            if (!_p.IsDial && _p.Steps.Count == 0) { _error.Text = "Add at least one step."; return; }
            if (_p.IsDial && _p.Right.Count + _p.Left.Count + _p.Press.Count == 0) { _error.Text = "Add steps for turning or pressing the dial."; return; }

            // Clear the lists the chosen type doesn't use.
            if (_p.IsDial) { _p.Steps.Clear(); _p.Repeat = false; }
            else { _p.Right.Clear(); _p.Left.Clear(); _p.Press.Clear(); }

            var s = Settings.Current;
            PresetLibrary.AssignSlot(_p, s.Presets);
            var index = s.Presets.FindIndex(x => x.Id == _p.Id);
            if (index >= 0) s.Presets[index] = _p; else s.Presets.Add(_p);
            s.Save();
            Main.Client?.PushLayout();

            var where = _p.ShowOnDeck ? "It's on your HaulDeck Layout page" : "It's saved";
            var slot = _p.Slot > 0 ? $", and on the deck as \"{(_p.IsDial ? "Preset dial" : "Preset key")} {_p.Slot}\"" : "";
            Navigate(new PresetsPage(Main, $"\"{_p.Name}\" {(_isNew ? "created" : "saved")}. {where}{slot}."));
        }
    }
}
