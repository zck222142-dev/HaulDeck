#if HAULDECK_DIAL_SLOTS
namespace Loupedeck.HaulDeckPlugin
{
    using System;

    /// <summary>
    /// "Preset dial 1…8" in the Loupedeck action list, for putting dial presets on any dial.
    /// Turning runs the preset's turn-right / turn-left steps; pressing runs its press steps.
    /// </summary>
    public class HaulDeckPresetDial : PluginDynamicAdjustment
    {
        public const Int32 Slots = 8;

        public HaulDeckPresetDial()
            : base(displayName: "Preset dial", description: "A dial preset made in the HaulDeck app", groupName: "HaulDeck - Presets", hasReset: true)
        {
            for (var i = 1; i <= Slots; i++)
                this.AddParameter(i.ToString(), $"Preset dial {i}", "HaulDeck - Presets");

            HaulDeckLink.PresetsChanged += () => this.AdjustmentValueChanged();
            HaulDeckLink.EnsureStarted();
        }

        private static HaulDeckPreset Slot(String actionParameter) =>
            Int32.TryParse(actionParameter, out var slot) ? HaulDeckLink.PresetInSlot("dial", slot) : null;

        protected override void ApplyAdjustment(String actionParameter, Int32 diff)
        {
            var preset = Slot(actionParameter);
            if (preset != null) HaulDeckLink.TurnDial(preset.Id, diff);
        }

        protected override void RunCommand(String actionParameter)
        {
            var preset = Slot(actionParameter);
            if (preset != null) HaulDeckLink.PressDial(preset.Id);
        }

        protected override String GetAdjustmentValue(String actionParameter) =>
            Slot(actionParameter)?.Name ?? "empty";
    }
}
#endif
