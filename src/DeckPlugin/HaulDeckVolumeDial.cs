#if HAULDECK_VOLUME_DIAL
namespace Loupedeck.HaulDeckPlugin
{
    using System;

    /// <summary>
    /// "Music volume" and "PC volume" dials you can put on any dial.
    /// Music volume controls the app picked in HaulDeck's Extras card (a browser, a music player…).
    /// Turn to change the volume, press to mute.
    /// </summary>
    public class HaulDeckVolumeDial : PluginDynamicAdjustment
    {
        public HaulDeckVolumeDial()
            : base(displayName: "Volume dial", description: "Music app volume or PC volume on the deck PC", groupName: "HaulDeck - Music & PC", hasReset: true)
        {
            this.AddParameter("pc:app_volume", "Music volume", "HaulDeck - Music & PC");
            this.AddParameter("pc:sys_volume", "PC volume", "HaulDeck - Music & PC");

            HaulDeckLink.PcChanged += () => { try { this.AdjustmentValueChanged("pc:app_volume"); } catch { } };
            HaulDeckLink.EnsureStarted();
        }

        protected override void ApplyAdjustment(String actionParameter, Int32 diff) =>
            HaulDeckLink.TurnDial(actionParameter, diff);

        protected override void RunCommand(String actionParameter) =>
            HaulDeckLink.PressDial(actionParameter);

        protected override String GetAdjustmentValue(String actionParameter)
        {
            if (!HaulDeckLink.AppConnected) return "HaulDeck?";
            if (actionParameter == "pc:app_volume")
            {
                if (String.IsNullOrEmpty(HaulDeckLink.PcAppName)) return "pick app";
                return HaulDeckLink.PcAppVolume >= 0 ? $"{HaulDeckLink.PcAppVolume}%" : "not playing";
            }
            return "";
        }
    }
}
#endif
