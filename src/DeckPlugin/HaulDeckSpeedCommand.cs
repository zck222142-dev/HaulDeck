namespace Loupedeck.HaulDeckPlugin
{
    using System;

    /// <summary>
    /// Live speed on a key. Press to switch mph / km/h.
    /// "HaulDeck app?" = the HaulDeck app isn't running on this PC,
    /// "Game PC?" = the app isn't connected to the game PC, "Game off" = the game isn't running.
    /// </summary>
    public class HaulDeckSpeedCommand : PluginDynamicCommand
    {
        private Boolean _metric;
        private String _lastText = "";

        public HaulDeckSpeedCommand()
            : base(displayName: "Speed", description: "Live truck speed (press for mph / km/h)", groupName: "HaulDeck - Gauges")
        {
            HaulDeckLink.StateChanged += this.OnStateChanged;
            HaulDeckLink.EnsureStarted();
        }

        protected override void RunCommand(String actionParameter)
        {
            this._metric = !this._metric;
            this.ActionImageChanged();
        }

        protected override BitmapImage GetCommandImage(String actionParameter, PluginImageSize imageSize)
        {
            using (var b = new BitmapBuilder(imageSize))
            {
                b.Clear(BitmapColor.Black);
                b.DrawText(this.Text());
                return b.ToImage();
            }
        }

        private String Text()
        {
            if (!HaulDeckLink.AppConnected) return "HaulDeck\napp?";
            if (!HaulDeckLink.HostConnected) return "Game\nPC?";
            var s = HaulDeckLink.State;
            if (!s.SdkActive) return "Game\noff";

            var speed = this._metric ? s.SpeedKph : s.SpeedMph;
            var text = $"{speed:0}\n{(this._metric ? "km/h" : "mph")}";
            if (s.Cruise > 0.1f)
            {
                var cc = this._metric ? s.Cruise * 3.6f : s.Cruise * 2.23694f;
                text += $"\nCC {cc:0}";
            }
            return text;
        }

        private void OnStateChanged()
        {
            var text = this.Text();
            if (text == this._lastText) return;
            this._lastText = text;
            this.ActionImageChanged();
        }
    }
}
