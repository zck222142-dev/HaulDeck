namespace Loupedeck.HaulDeckPlugin
{
    using System;

    /// <summary>
    /// "Preset key 1…24" in the Loupedeck action list, for placing presets on keys yourself.
    /// The key shows the preset's real name (it's assigned in the HaulDeck app).
    /// </summary>
    public class HaulDeckPresetCommand : PluginDynamicCommand
    {
        public const Int32 Slots = 24;

        public HaulDeckPresetCommand() : base()
        {
            for (var i = 1; i <= Slots; i++)
                this.AddParameter(i.ToString(), $"Preset key {i}", "HaulDeck - Presets");

            HaulDeckLink.PresetsChanged += () => this.ActionImageChanged(null);
            HaulDeckLink.StateChanged += this.OnStateChanged;
            HaulDeckLink.EnsureStarted();
        }

        private Boolean _lastHost;

        private void OnStateChanged()
        {
            if (HaulDeckLink.HostConnected == this._lastHost) return;
            this._lastHost = HaulDeckLink.HostConnected;
            this.ActionImageChanged(null);
        }

        private static HaulDeckPreset Slot(String actionParameter) =>
            Int32.TryParse(actionParameter, out var slot) ? HaulDeckLink.PresetInSlot("button", slot) : null;

        protected override void RunCommand(String actionParameter)
        {
            var preset = Slot(actionParameter);
            if (preset != null) HaulDeckLink.RunPreset(preset.Id);
        }

        protected override BitmapImage GetCommandImage(String actionParameter, PluginImageSize imageSize) =>
            HaulDeckActions.DrawPreset(Slot(actionParameter), imageSize);
    }
}
