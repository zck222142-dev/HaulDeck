namespace Loupedeck.HaulDeckPlugin
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>One truck control. Ids match the HaulDeck game plugin and the HaulDeck app.</summary>
    public sealed class HaulDeckAction
    {
        public HaulDeckAction(String id, String label, String group, Func<HaulDeckState, Boolean> isOn = null)
        {
            this.Id = id; this.Label = label; this.Group = group; this.IsOn = isOn;
        }
        public String Id { get; }
        public String Label { get; }
        public String Group { get; }
        public Func<HaulDeckState, Boolean> IsOn { get; }   // null = no on/off state (horn, suspension…)
    }

    /// <summary>Shared list of controls plus the key drawing used by single keys and the layout page.</summary>
    public static class HaulDeckActions
    {
        public const String SpeedGauge = "gauge_speed";

        public static readonly HaulDeckAction[] All =
        {
            new HaulDeckAction("lights",            "Lights",        "HaulDeck - Lights", s => s.LowBeam || s.LightParking),
            new HaulDeckAction("high_beam",         "High Beam",     "HaulDeck - Lights", s => s.HighBeam),
            new HaulDeckAction("hazards",           "Hazards",       "HaulDeck - Lights", s => s.Hazards),
            new HaulDeckAction("beacon",            "Beacon",        "HaulDeck - Lights", s => s.Beacon),
            new HaulDeckAction("blinker_left",      "◀ Blinker",     "HaulDeck - Lights", s => s.BlinkerLeft),
            new HaulDeckAction("blinker_right",     "Blinker ▶",     "HaulDeck - Lights", s => s.BlinkerRight),
            new HaulDeckAction("light_horn",        "Flash",         "HaulDeck - Lights"),
            new HaulDeckAction("cabin_light",       "Cabin Light",   "HaulDeck - Lights"),

            new HaulDeckAction("engine",            "Engine",        "HaulDeck - Truck", s => s.Engine),
            new HaulDeckAction("electric",          "Electric",      "HaulDeck - Truck", s => s.Electric),
            new HaulDeckAction("parking_brake",     "Park Brake",    "HaulDeck - Truck", s => s.ParkingBrake),
            new HaulDeckAction("wipers",            "Wipers",        "HaulDeck - Truck", s => s.Wipers),
            new HaulDeckAction("horn",              "Horn",          "HaulDeck - Truck"),
            new HaulDeckAction("air_horn",          "Air Horn",      "HaulDeck - Truck"),
            new HaulDeckAction("diff_lock",         "Diff Lock",     "HaulDeck - Truck", s => s.DiffLock),

            new HaulDeckAction("cruise",            "Cruise",        "HaulDeck - Cruise & Braking", s => s.Cruise > 0.1f),
            new HaulDeckAction("cruise_up",         "Cruise +",      "HaulDeck - Cruise & Braking"),
            new HaulDeckAction("cruise_down",       "Cruise −",      "HaulDeck - Cruise & Braking"),
            new HaulDeckAction("cruise_resume",     "Resume",        "HaulDeck - Cruise & Braking"),
            new HaulDeckAction("engine_brake",      "Engine Brake",  "HaulDeck - Cruise & Braking"),
            new HaulDeckAction("retarder_up",       "Retarder +",    "HaulDeck - Cruise & Braking"),
            new HaulDeckAction("retarder_down",     "Retarder −",    "HaulDeck - Cruise & Braking"),
            new HaulDeckAction("trailer_brake",     "Trailer Brake", "HaulDeck - Cruise & Braking"),

            new HaulDeckAction("susp_front_up",     "Front ▲",       "HaulDeck - Suspension"),
            new HaulDeckAction("susp_front_down",   "Front ▼",       "HaulDeck - Suspension"),
            new HaulDeckAction("susp_rear_up",      "Rear ▲",        "HaulDeck - Suspension"),
            new HaulDeckAction("susp_rear_down",    "Rear ▼",        "HaulDeck - Suspension"),
            new HaulDeckAction("susp_reset",        "Susp Reset",    "HaulDeck - Suspension"),

            new HaulDeckAction("trailer",           "Trailer",       "HaulDeck - Trailer", s => s.TrailerConnected),
            new HaulDeckAction("lift_axle",         "Lift Axle",     "HaulDeck - Trailer", s => s.LiftAxle),
            new HaulDeckAction("trailer_lift_axle", "Trl Lift Axle", "HaulDeck - Trailer", s => s.TrailerLiftAxle),
            new HaulDeckAction("trailer_susp_up",   "Trl Susp ▲",    "HaulDeck - Trailer"),
            new HaulDeckAction("trailer_susp_down", "Trl Susp ▼",    "HaulDeck - Trailer"),
        };

        public static readonly Dictionary<String, HaulDeckAction> ById = All.ToDictionary(a => a.Id);

        private static readonly BitmapColor OnColor = new BitmapColor(30, 140, 60);
        private static readonly BitmapColor OffColor = new BitmapColor(40, 36, 32);
        private static readonly BitmapColor OfflineColor = new BitmapColor(90, 25, 25);

        /// <summary>mph or km/h on speed keys (toggled by pressing a speed key).</summary>
        public static Boolean Metric { get; set; }

        public static Boolean IsOn(String id)
        {
            return HaulDeckLink.GameRunning && ById.TryGetValue(id, out var a) && a.IsOn != null && a.IsOn(HaulDeckLink.State);
        }

        public static BitmapImage DrawAction(String id, PluginImageSize size)
        {
            if (!ById.TryGetValue(id, out var action)) return null;
            var online = HaulDeckLink.GameRunning;
            var on = IsOn(id);
            using (var b = new BitmapBuilder(size))
            {
                b.Clear(!online ? OfflineColor : on ? OnColor : OffColor);
                b.DrawText(action.Label);
                return b.ToImage();
            }
        }

        private static readonly BitmapColor PresetColor = new BitmapColor(70, 50, 15);
        private static readonly BitmapColor PresetRunningColor = new BitmapColor(30, 140, 60);

        /// <summary>Preset key: amber-brown when idle, green while running (repeating presets).</summary>
        public static BitmapImage DrawPreset(HaulDeckPreset preset, PluginImageSize size)
        {
            using (var b = new BitmapBuilder(size))
            {
                if (preset == null)
                {
                    b.Clear(new BitmapColor(25, 25, 25));
                    b.DrawText("empty");
                    return b.ToImage();
                }
                b.Clear(preset.Running ? PresetRunningColor : HaulDeckLink.HostConnected ? PresetColor : OfflineColor);
                b.DrawText((preset.Repeat ? (preset.Running ? "■ " : "▶ ") : "★ ") + preset.Name);
                return b.ToImage();
            }
        }

        public static String SpeedText()
        {
            if (!HaulDeckLink.AppConnected) return "HaulDeck\napp?";
            if (!HaulDeckLink.HostConnected) return "Game\nPC?";
            var s = HaulDeckLink.State;
            if (!s.SdkActive) return "Game\noff";

            var speed = Metric ? s.SpeedKph : s.SpeedMph;
            var text = $"{speed:0}\n{(Metric ? "km/h" : "mph")}";
            if (s.Cruise > 0.1f)
            {
                var cc = Metric ? s.Cruise * 3.6f : s.Cruise * 2.23694f;
                text += $"\nCC {cc:0}";
            }
            return text;
        }

        public static BitmapImage DrawSpeed(PluginImageSize size)
        {
            using (var b = new BitmapBuilder(size))
            {
                b.Clear(BitmapColor.Black);
                b.DrawText(SpeedText());
                return b.ToImage();
            }
        }
    }
}
