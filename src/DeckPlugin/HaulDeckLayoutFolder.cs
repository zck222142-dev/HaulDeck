namespace Loupedeck.HaulDeckPlugin
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;

    /// <summary>
    /// "HaulDeck Layout": put this one key on your deck. Pressing it opens a full page (or
    /// pages) of keys built from the layout chosen in the HaulDeck app: Essentials, Full
    /// Cockpit, Heavy Haul or Custom. Change the layout in the app and the page updates.
    /// </summary>
    public class HaulDeckLayoutFolder : PluginDynamicFolder
    {
        private readonly Dictionary<String, Boolean> _drawn = new Dictionary<String, Boolean>();
        private readonly Dictionary<String, DateTime> _touchedAt = new Dictionary<String, DateTime>();
        private Boolean _lastOnline;
        private String _lastSpeed = "";
        private Timer _refreshTimer;
        private Int32 _refreshPending;

        public HaulDeckLayoutFolder()
        {
            this.DisplayName = "HaulDeck Layout";
            this.GroupName = "HaulDeck";

            HaulDeckLink.StateChanged += this.OnStateChanged;
            HaulDeckLink.LayoutChanged += this.OnLayoutChanged;
            HaulDeckLink.PresetsChanged += this.OnPresetsChanged;
            HaulDeckLink.EnsureStarted();
        }

        private const String PresetPrefix = "preset:";
        private const String DialPressPrefix = "dialpress:";

        private static Boolean IsPresetKey(String id, out HaulDeckPreset preset)
        {
            preset = id != null && id.StartsWith(PresetPrefix) ? HaulDeckLink.FindPreset(id.Substring(PresetPrefix.Length)) : null;
            return preset != null;
        }

        public override PluginDynamicFolderNavigation GetNavigationArea(DeviceType _) => PluginDynamicFolderNavigation.ButtonArea;

        /// <summary>The keys on the page, in layout order. Extra pages are added automatically.</summary>
        public override IEnumerable<String> GetButtonPressActionNames(DeviceType _)
        {
            var layout = HaulDeckLink.Layout;
            if (layout.Length == 0)
                layout = new[] { HaulDeckActions.SpeedGauge, "lights", "high_beam", "hazards", "engine", "parking_brake", "cruise", "horn" };

            return layout
                .Where(id => id == HaulDeckActions.SpeedGauge || HaulDeckActions.ById.ContainsKey(id) || IsPresetKey(id, out _))
                .Select(id => this.CreateCommandName(id))
                .ToArray();
        }

#if HAULDECK_FOLDER_DIALS
        /// <summary>Dial presets go on the deck's dials.</summary>
        public override IEnumerable<String> GetEncoderRotateActionNames(DeviceType _) =>
            HaulDeckLink.LayoutDials.Where(id => HaulDeckLink.FindPreset(id) != null).Select(id => this.CreateAdjustmentName(id)).ToArray();

        public override IEnumerable<String> GetEncoderPressActionNames(DeviceType _) =>
            HaulDeckLink.LayoutDials.Where(id => HaulDeckLink.FindPreset(id) != null).Select(id => this.CreateCommandName(DialPressPrefix + id)).ToArray();

        public override void ApplyAdjustment(String actionParameter, Int32 diff) => HaulDeckLink.TurnDial(actionParameter, diff);

        public override String GetAdjustmentValue(String actionParameter) => HaulDeckLink.FindPreset(actionParameter)?.Name;
#endif

        public override String GetButtonDisplayName(PluginImageSize imageSize) => "HaulDeck";

        public override String GetCommandDisplayName(String actionParameter, PluginImageSize imageSize)
        {
            if (actionParameter == HaulDeckActions.SpeedGauge) return HaulDeckActions.SpeedText();
            if (IsPresetKey(actionParameter, out var preset)) return preset.Name;
            if (actionParameter.StartsWith(DialPressPrefix)) return HaulDeckLink.FindPreset(actionParameter.Substring(DialPressPrefix.Length))?.Name;
            return HaulDeckActions.ById.TryGetValue(actionParameter, out var a) ? a.Label : null;
        }

        public override BitmapImage GetCommandImage(String actionParameter, PluginImageSize imageSize)
        {
            if (actionParameter == HaulDeckActions.SpeedGauge) return HaulDeckActions.DrawSpeed(imageSize);
            if (IsPresetKey(actionParameter, out var preset)) return HaulDeckActions.DrawPreset(preset, imageSize);
            if (actionParameter.StartsWith(DialPressPrefix)) return null;   // name is enough
            return HaulDeckActions.DrawAction(actionParameter, imageSize);
        }

        public override void RunCommand(String actionParameter)
        {
            if (IsPresetKey(actionParameter, out var preset)) { HaulDeckLink.RunPreset(preset.Id); return; }
            if (actionParameter.StartsWith(DialPressPrefix)) { HaulDeckLink.PressDial(actionParameter.Substring(DialPressPrefix.Length)); return; }
            if (actionParameter == HaulDeckActions.SpeedGauge)
            {
                HaulDeckActions.Metric = !HaulDeckActions.Metric;
                this.Refresh(actionParameter);
                return;
            }
            if (!HaulDeckActions.ById.ContainsKey(actionParameter)) return;
            lock (this._touchedAt)
            {
                if (this._touchedAt.TryGetValue(actionParameter, out var t) && (DateTime.UtcNow - t).TotalMilliseconds < 1500)
                    return;   // already sent as down/up by the touch handler
            }
            HaulDeckLink.Press(actionParameter);
        }

#if HAULDECK_FOLDER_HOLD
        public override Boolean ProcessTouchEvent(String actionParameter, DeviceTouchEvent touchEvent)
        {
            if (HaulDeckActions.ById.ContainsKey(actionParameter))
            {
                if (touchEvent.EventType == DeviceTouchEventType.TouchDown)
                {
                    lock (this._touchedAt) this._touchedAt[actionParameter] = DateTime.UtcNow;
                    HaulDeckLink.Down(actionParameter);
                }
                else if (touchEvent.EventType == DeviceTouchEventType.TouchUp)
                {
                    lock (this._touchedAt) this._touchedAt[actionParameter] = DateTime.UtcNow;
                    HaulDeckLink.Up(actionParameter);
                }
            }
            return base.ProcessTouchEvent(actionParameter, touchEvent);
        }
#endif

        // ---------------- live updates ----------------

        private void OnLayoutChanged()
        {
            this._drawn.Clear();
            this.ButtonActionNamesChanged();
#if HAULDECK_FOLDER_DIALS
            this.EncoderActionNamesChanged();
#endif
        }

        // Preset names / running state changed: redraw preset keys.
        private void OnPresetsChanged()
        {
            foreach (var id in HaulDeckLink.Layout)
                if (id.StartsWith(PresetPrefix)) this.Refresh(id);
        }

        private void OnStateChanged()
        {
            var online = HaulDeckLink.GameRunning;
            var all = online != this._lastOnline;
            this._lastOnline = online;

            var changed = new List<String>();
            foreach (var id in HaulDeckLink.Layout)
            {
                if (!HaulDeckActions.ById.ContainsKey(id)) continue;
                var on = HaulDeckActions.IsOn(id);
                if (all || !this._drawn.TryGetValue(id, out var was) || was != on)
                {
                    this._drawn[id] = on;
                    changed.Add(id);
                }
            }

            var speed = HaulDeckActions.SpeedText();
            if (speed != this._lastSpeed)
            {
                this._lastSpeed = speed;
                changed.Add(HaulDeckActions.SpeedGauge);
            }

            foreach (var id in changed) this.Refresh(id);
        }

        private void Refresh(String actionParameter)
        {
#if HAULDECK_FOLDER_REFRESH
            this.CommandImageChanged(actionParameter);
#else
            // Fallback: ask for the whole page again, at most a few times a second.
            if (Interlocked.Exchange(ref this._refreshPending, 1) == 1) return;
            this._refreshTimer?.Dispose();
            this._refreshTimer = new Timer(_ =>
            {
                Interlocked.Exchange(ref this._refreshPending, 0);
                try { this.ButtonActionNamesChanged(); } catch { }
            }, null, 250, Timeout.Infinite);
#endif
        }
    }
}
