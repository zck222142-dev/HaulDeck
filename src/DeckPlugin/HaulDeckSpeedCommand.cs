namespace Loupedeck.HaulDeckPlugin
{
    using System;

    /// <summary>Live speed on a single key. Press to switch mph / km/h.</summary>
    public class HaulDeckSpeedCommand : PluginDynamicCommand
    {
        private String _lastText = "";

        public HaulDeckSpeedCommand()
            : base(displayName: "Speed", description: "Live truck speed (press for mph / km/h)", groupName: "HaulDeck - Gauges")
        {
            HaulDeckLink.StateChanged += this.OnStateChanged;
            HaulDeckLink.EnsureStarted();
        }

        protected override void RunCommand(String actionParameter)
        {
            HaulDeckActions.Metric = !HaulDeckActions.Metric;
            this.ActionImageChanged();
        }

        protected override BitmapImage GetCommandImage(String actionParameter, PluginImageSize imageSize) =>
            HaulDeckActions.DrawSpeed(imageSize);

        private void OnStateChanged()
        {
            var text = HaulDeckActions.SpeedText();
            if (text == this._lastText) return;
            this._lastText = text;
            this.ActionImageChanged();
        }
    }
}
