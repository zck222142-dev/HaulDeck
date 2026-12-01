using System.Collections.Generic;
using System.Linq;

namespace HaulDeck
{
    /// <summary>A truck control the deck can trigger. Ids match the game plugin.</summary>
    public sealed class TruckAction
    {
        public TruckAction(string id, string label, string group)
        {
            Id = id; Label = label; Group = group;
        }
        public string Id { get; }
        public string Label { get; }
        public string Group { get; }
    }

    public sealed class LayoutPreset
    {
        public LayoutPreset(string id, string name, string description, params string[] actions)
        {
            Id = id; Name = name; Description = description; Actions = actions;
        }
        public string Id { get; }
        public string Name { get; }
        public string Description { get; }
        public string[] Actions { get; }
    }

    public static class Catalog
    {
        public const string SpeedGauge = "gauge_speed";

        public static readonly TruckAction[] All =
        {
            new TruckAction("lights", "Lights", "Lights"),
            new TruckAction("high_beam", "High Beam", "Lights"),
            new TruckAction("hazards", "Hazards", "Lights"),
            new TruckAction("beacon", "Beacon", "Lights"),
            new TruckAction("blinker_left", "Left Blinker", "Lights"),
            new TruckAction("blinker_right", "Right Blinker", "Lights"),
            new TruckAction("light_horn", "Flash Lights", "Lights"),
            new TruckAction("cabin_light", "Cabin Light", "Lights"),

            new TruckAction("engine", "Engine", "Truck"),
            new TruckAction("electric", "Electric", "Truck"),
            new TruckAction("parking_brake", "Parking Brake", "Truck"),
            new TruckAction("wipers", "Wipers", "Truck"),
            new TruckAction("horn", "Horn", "Truck"),
            new TruckAction("air_horn", "Air Horn", "Truck"),
            new TruckAction("diff_lock", "Diff Lock", "Truck"),

            new TruckAction("cruise", "Cruise Control", "Cruise & Braking"),
            new TruckAction("cruise_up", "Cruise Faster", "Cruise & Braking"),
            new TruckAction("cruise_down", "Cruise Slower", "Cruise & Braking"),
            new TruckAction("cruise_resume", "Cruise Resume", "Cruise & Braking"),
            new TruckAction("engine_brake", "Engine Brake", "Cruise & Braking"),
            new TruckAction("retarder_up", "Retarder Up", "Cruise & Braking"),
            new TruckAction("retarder_down", "Retarder Down", "Cruise & Braking"),
            new TruckAction("trailer_brake", "Trailer Brake", "Cruise & Braking"),

            new TruckAction("susp_front_up", "Front Susp Up", "Suspension"),
            new TruckAction("susp_front_down", "Front Susp Down", "Suspension"),
            new TruckAction("susp_rear_up", "Rear Susp Up", "Suspension"),
            new TruckAction("susp_rear_down", "Rear Susp Down", "Suspension"),
            new TruckAction("susp_reset", "Susp Reset", "Suspension"),

            new TruckAction("trailer", "Trailer Attach", "Trailer"),
            new TruckAction("lift_axle", "Lift Axle", "Trailer"),
            new TruckAction("trailer_lift_axle", "Trailer Lift Axle", "Trailer"),
            new TruckAction("trailer_susp_up", "Trailer Susp Up", "Trailer"),
            new TruckAction("trailer_susp_down", "Trailer Susp Down", "Trailer"),

            // Controls for the deck PC itself (handled by HaulDeck on that PC, not sent to the truck)
            new TruckAction("pc_play_pause", "Play / Pause", "PC & Music"),
            new TruckAction("pc_prev", "Previous Track", "PC & Music"),
            new TruckAction("pc_next", "Next Track", "PC & Music"),
            new TruckAction("pc_app_vol_up", "App Volume +", "PC & Music"),
            new TruckAction("pc_app_vol_down", "App Volume −", "PC & Music"),
            new TruckAction("pc_app_mute", "App Mute", "PC & Music"),
            new TruckAction("pc_sys_vol_up", "PC Volume +", "PC & Music"),
            new TruckAction("pc_sys_vol_down", "PC Volume −", "PC & Music"),
            new TruckAction("pc_sys_mute", "PC Mute", "PC & Music"),
        };

        public static readonly string[] MusicKeys = { "pc_play_pause", "pc_prev", "pc_next", "pc_app_mute" };

        public static readonly LayoutPreset[] Presets =
        {
            new LayoutPreset("essentials", "Essentials",
                "The everyday basics: lights, engine, brakes, cruise and a live speed readout.",
                SpeedGauge, "lights", "high_beam", "hazards", "engine", "parking_brake", "cruise", "horn"),

            new LayoutPreset("full_cockpit", "Full Cockpit",
                "Every cab control: blinkers, beacon, wipers, horns, cruise +/-, engine brake and retarder.",
                SpeedGauge, "lights", "high_beam", "hazards", "beacon", "blinker_left", "blinker_right",
                "engine", "electric", "parking_brake", "cruise", "cruise_up", "cruise_down", "cruise_resume",
                "wipers", "horn", "air_horn", "diff_lock", "engine_brake", "retarder_up", "retarder_down",
                "light_horn", "cabin_light"),

            new LayoutPreset("heavy_haul", "Heavy Haul",
                "Built for big loads: trailer, lift axles, truck and trailer suspension, retarder and diff lock.",
                SpeedGauge, "lights", "hazards", "engine", "parking_brake", "cruise",
                "trailer", "lift_axle", "trailer_lift_axle", "trailer_brake",
                "susp_front_up", "susp_front_down", "susp_rear_up", "susp_rear_down", "susp_reset",
                "trailer_susp_up", "trailer_susp_down", "diff_lock", "retarder_up", "retarder_down"),
        };

        public static TruckAction Find(string id) => All.FirstOrDefault(a => a.Id == id);

        public static IReadOnlyList<string> ActionsForCurrentLayout()
        {
            var s = Settings.Current;
            if (s.Layout == "custom") return s.CustomActions;
            var preset = Presets.FirstOrDefault(p => p.Id == s.Layout) ?? Presets[0];
            return preset.Actions;
        }
    }
}
