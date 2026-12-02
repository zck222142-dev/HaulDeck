using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace HaulDeck.UI.Pages
{
    // =====================================================================
    // Pick a premade layout or build a custom one
    // =====================================================================
    public sealed class LayoutPage : PageBase
    {
        public LayoutPage(MainWindow main) : base(main)
        {
            var presets = new StackPanel();
            foreach (var p in Catalog.Presets)
            {
                var preset = p;
                var count = preset.Actions.Length;
                presets.Children.Add(Ui.Choice(preset.Name, $"{preset.Description}  ({count} buttons)", () => Apply(preset.Id),
                    Settings.Current.Layout == preset.Id ? "Current" : null));
            }

            Content = Ui.Stack(
                Ui.Title("Choose a layout"),
                Ui.Subtitle("This is what the \"HaulDeck Layout\" key opens on your deck. Change it any time and the deck updates right away."),
                presets,
                Ui.Choice("Custom setup", "Pick exactly which controls you want.", () => Navigate(new CustomLayoutPage(Main)),
                    Settings.Current.Layout == "custom" ? "Current" : null));
        }

        private void Apply(string id)
        {
            var s = Settings.Current;
            s.Layout = id;
            s.Save();
            Main.Client?.PushLayout(); Main.Phone.PushLayout();
            Main.Continue();
        }
    }

    public sealed class CustomLayoutPage : PageBase
    {
        private readonly Dictionary<string, CheckBox> _boxes = new Dictionary<string, CheckBox>();

        public CustomLayoutPage(MainWindow main) : base(main)
        {
            var s = Settings.Current;
            var selected = new HashSet<string>(s.Layout == "custom" ? s.CustomActions : Catalog.ActionsForCurrentLayout());

            var lists = new StackPanel();
            var speed = Ui.Check("Live speed display", selected.Contains(Catalog.SpeedGauge));
            _boxes[Catalog.SpeedGauge] = speed;
            lists.Children.Add(Ui.Heading("Gauges"));
            lists.Children.Add(speed);

            foreach (var group in Catalog.All.GroupBy(a => a.Group))
            {
                lists.Children.Add(Ui.Heading(group.Key));
                foreach (var action in group)
                {
                    var box = Ui.Check(action.Label, selected.Contains(action.Id));
                    _boxes[action.Id] = box;
                    lists.Children.Add(box);
                }
            }

            Content = Ui.Stack(
                Ui.Title("Custom setup"),
                Ui.Subtitle("Tick the controls you want on your deck. They're placed in this order."),
                lists,
                Ui.Row(
                    Ui.Primary("Save layout", Save),
                    Ui.Secondary("Back", () => Navigate(new LayoutPage(Main)))));
        }

        private void Save()
        {
            var s = Settings.Current;
            s.CustomActions = _boxes.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToList();
            if (s.CustomActions.Count == 0)
            {
                MessageBox.Show(Main, "Pick at least one control.", "HaulDeck");
                return;
            }
            s.Layout = "custom";
            s.Save();
            Main.Client?.PushLayout(); Main.Phone.PushLayout();
            Main.Continue();
        }
    }
}
