namespace Loupedeck.HaulDeckPlugin
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// Every truck control as a deck key. In the Loupedeck app they're under HaulDeck, grouped as
    /// Lights / Truck / Cruise &amp; Braking / Suspension / Trailer. Keys turn green when that
    /// thing is on in the truck, grey when off, dark red when the game isn't connected.
    ///
    /// Press-and-hold: when built with HAULDECK_HOLD (the HaulDeck app's builder does this when
    /// the SDK supports it), touching a key holds the control until you lift your finger.
    /// </summary>
    public class HaulDeckTruckCommand : PluginDynamicCommand
    {
        private sealed class TruckAction
        {
            public TruckAction(String id, String label, String group, Func<HaulDeckState, Boolean> isOn = null)
            {
                this.Id = id; this.Label = label; this.Group = group; this.IsOn = isOn;
            }
            public String Id { get; }
            public String Label { get; }
            public String Group { get; }
            public Func<HaulDeckState, Boolean> IsOn { get; }
        }

        // Ids match the HaulDeck game plugin.
        private static readonly TruckAction[] Actions =
        {
            new TruckAction("lights",            "Lights",          "HaulDeck - Lights", s => s.LowBeam || s.LightParking),
            new TruckAction("high_beam",         "High Beam",       "HaulDeck - Lights", s => s.HighBeam),
            new TruckAction("hazards",           "Hazards",         "HaulDeck - Lights", s => s.Hazards),
            new TruckAction("beacon",            "Beacon",          "HaulDeck - Lights", s => s.Beacon),
            new TruckAction("blinker_left",      "◀ Blinker",       "HaulDeck - Lights", s => s.BlinkerLeft),
            new TruckAction("blinker_right",     "Blinker ▶",       "HaulDeck - Lights", s => s.BlinkerRight),
            new TruckAction("light_horn",        "Flash",           "HaulDeck - Lights"),
            new TruckAction("cabin_light",       "Cabin Light",     "HaulDeck - Lights"),

            new TruckAction("engine",            "Engine",          "HaulDeck - Truck", s => s.Engine),
            new TruckAction("electric",          "Electric",        "HaulDeck - Truck", s => s.Electric),
            new TruckAction("parking_brake",     "Park Brake",      "HaulDeck - Truck", s => s.ParkingBrake),
            new TruckAction("wipers",            "Wipers",          "HaulDeck - Truck", s => s.Wipers),
            new TruckAction("horn",              "Horn",            "HaulDeck - Truck"),
            new TruckAction("air_horn",          "Air Horn",        "HaulDeck - Truck"),
            new TruckAction("diff_lock",         "Diff Lock",       "HaulDeck - Truck", s => s.DiffLock),

            new TruckAction("cruise",            "Cruise",          "HaulDeck - Cruise & Braking", s => s.Cruise > 0.1f),
            new TruckAction("cruise_up",         "Cruise +",        "HaulDeck - Cruise & Braking"),
            new TruckAction("cruise_down",       "Cruise −",        "HaulDeck - Cruise & Braking"),
            new TruckAction("cruise_resume",     "Resume",          "HaulDeck - Cruise & Braking"),
            new TruckAction("engine_brake",      "Engine Brake",    "HaulDeck - Cruise & Braking"),
            new TruckAction("retarder_up",       "Retarder +",      "HaulDeck - Cruise & Braking"),
            new TruckAction("retarder_down",     "Retarder −",      "HaulDeck - Cruise & Braking"),
            new TruckAction("trailer_brake",     "Trailer Brake",   "HaulDeck - Cruise & Braking"),

            new TruckAction("susp_front_up",     "Front ▲",         "HaulDeck - Suspension"),
            new TruckAction("susp_front_down",   "Front ▼",         "HaulDeck - Suspension"),
            new TruckAction("susp_rear_up",      "Rear ▲",          "HaulDeck - Suspension"),
            new TruckAction("susp_rear_down",    "Rear ▼",          "HaulDeck - Suspension"),
            new TruckAction("susp_reset",        "Susp Reset",      "HaulDeck - Suspension"),

            new TruckAction("trailer",           "Trailer",         "HaulDeck - Trailer", s => s.TrailerConnected),
            new TruckAction("lift_axle",         "Lift Axle",       "HaulDeck - Trailer", s => s.LiftAxle),
            new TruckAction("trailer_lift_axle", "Trl Lift Axle",   "HaulDeck - Trailer", s => s.TrailerLiftAxle),
            new TruckAction("trailer_susp_up",   "Trl Susp ▲",      "HaulDeck - Trailer"),
            new TruckAction("trailer_susp_down", "Trl Susp ▼",      "HaulDeck - Trailer"),
        };

        private static readonly Dictionary<String, TruckAction> ById = Actions.ToDictionary(a => a.Id);

        private static readonly BitmapColor OnColor = new BitmapColor(30, 140, 60);
        private static readonly BitmapColor OffColor = new BitmapColor(40, 36, 32);
        private static readonly BitmapColor OfflineColor = new BitmapColor(90, 25, 25);

        private readonly Dictionary<String, Boolean> _drawn = new Dictionary<String, Boolean>();
        private Boolean _lastOnline;

        // Set when a touch already handled the key, so the matching RunCommand doesn't press again.
        private readonly Dictionary<String, DateTime> _touchedAt = new Dictionary<String, DateTime>();

        public HaulDeckTruckCommand() : base()
        {
            foreach (var a in Actions)
                this.AddParameter(a.Id, a.Label, a.Group);

            HaulDeckLink.StateChanged += this.OnStateChanged;
            HaulDeckLink.EnsureStarted();
        }

        protected override void RunCommand(String actionParameter)
        {
            if (!ById.ContainsKey(actionParameter)) return;
            lock (this._touchedAt)
            {
                if (this._touchedAt.TryGetValue(actionParameter, out var t) && (DateTime.UtcNow - t).TotalMilliseconds < 1500)
                    return;   // already sent as down/up by the touch handler
            }
            HaulDeckLink.Press(actionParameter);
        }

#if HAULDECK_HOLD
        protected override Boolean ProcessTouchEvent(String actionParameter, DeviceTouchEvent touchEvent)
        {
            if (!ById.ContainsKey(actionParameter)) return base.ProcessTouchEvent(actionParameter, touchEvent);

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
            return base.ProcessTouchEvent(actionParameter, touchEvent);
        }
#endif

        protected override BitmapImage GetCommandImage(String actionParameter, PluginImageSize imageSize)
        {
            if (!ById.TryGetValue(actionParameter, out var action)) return null;

            var online = HaulDeckLink.GameRunning;
            var on = online && action.IsOn != null && action.IsOn(HaulDeckLink.State);

            using (var b = new BitmapBuilder(imageSize))
            {
                b.Clear(!online ? OfflineColor : on ? OnColor : OffColor);
                b.DrawText(action.Label);
                return b.ToImage();
            }
        }

        // Redraw only keys whose on/off actually changed (speed updates come many times a second).
        private void OnStateChanged()
        {
            var online = HaulDeckLink.GameRunning;
            var all = online != this._lastOnline;
            this._lastOnline = online;

            foreach (var a in Actions)
            {
                var on = online && a.IsOn != null && a.IsOn(HaulDeckLink.State);
                if (all || !this._drawn.TryGetValue(a.Id, out var was) || was != on)
                {
                    this._drawn[a.Id] = on;
                    this.ActionImageChanged(a.Id);
                }
            }
        }
    }
}
