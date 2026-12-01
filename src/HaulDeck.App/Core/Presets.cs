using System;
using System.Collections.Generic;
using System.Linq;
using HaulDeck.Net;

namespace HaulDeck
{
    public enum StepKind { Tap, Hold, Down, Up, Wait }

    /// <summary>One step of a preset, e.g. "Hold Horn for 400 ms, only if engine is on".</summary>
    public class PresetStep
    {
        public StepKind Kind { get; set; } = StepKind.Tap;
        public string Action { get; set; } = "horn";
        public int Ms { get; set; } = 400;               // Hold length / Wait length
        public string Condition { get; set; } = "";      // "" or "<flag>:on" / "<flag>:off"

        public PresetStep Clone() => new PresetStep { Kind = Kind, Action = Action, Ms = Ms, Condition = Condition };
    }

    /// <summary>A user-made routine that shows up on the deck as a key or a dial.</summary>
    public class Preset
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N").Substring(0, 10);
        public string Name { get; set; } = "New preset";
        public string Kind { get; set; } = "button";     // "button" or "dial"
        public bool Repeat { get; set; }                 // button: press to start, press again to stop
        public bool ShowOnDeck { get; set; } = true;     // add to the HaulDeck Layout page
        public int Slot { get; set; }                    // "Preset key N" / "Preset dial N" in Loupedeck

        public List<PresetStep> Steps { get; set; } = new List<PresetStep>();   // button
        public List<PresetStep> Right { get; set; } = new List<PresetStep>();   // dial turned right (per click)
        public List<PresetStep> Left { get; set; } = new List<PresetStep>();    // dial turned left (per click)
        public List<PresetStep> Press { get; set; } = new List<PresetStep>();   // dial pressed

        public bool IsDial => Kind == "dial";

        public Preset Clone() => new Preset
        {
            Id = Id, Name = Name, Kind = Kind, Repeat = Repeat, ShowOnDeck = ShowOnDeck, Slot = Slot,
            Steps = Steps.Select(s => s.Clone()).ToList(),
            Right = Right.Select(s => s.Clone()).ToList(),
            Left = Left.Select(s => s.Clone()).ToList(),
            Press = Press.Select(s => s.Clone()).ToList(),
        };
    }

    /// <summary>Things a step can check before running ("only if …").</summary>
    public sealed class PresetCondition
    {
        public PresetCondition(string flag, string label, Func<TruckState, bool> test)
        {
            Flag = flag; Label = label; Test = test;
        }
        public string Flag { get; }
        public string Label { get; }
        public Func<TruckState, bool> Test { get; }
    }

    public static class PresetLibrary
    {
        public const int ButtonSlots = 24;
        public const int DialSlots = 8;

        public static readonly PresetCondition[] Conditions =
        {
            new PresetCondition("lights", "Lights", s => s.LowBeam || s.LightParking),
            new PresetCondition("high_beam", "High beam", s => s.HighBeam),
            new PresetCondition("hazards", "Hazards", s => s.Hazards),
            new PresetCondition("beacon", "Beacon", s => s.Beacon),
            new PresetCondition("engine", "Engine", s => s.Engine),
            new PresetCondition("electric", "Electric", s => s.Electric),
            new PresetCondition("parking_brake", "Parking brake", s => s.ParkingBrake),
            new PresetCondition("wipers", "Wipers", s => s.Wipers),
            new PresetCondition("cruise", "Cruise control", s => s.Cruise > 0.1f),
            new PresetCondition("diff_lock", "Diff lock", s => s.DiffLock),
            new PresetCondition("trailer", "Trailer attached", s => s.TrailerConnected),
            new PresetCondition("lift_axle", "Lift axle", s => s.LiftAxle),
            new PresetCondition("trailer_lift_axle", "Trailer lift axle", s => s.TrailerLiftAxle),
            new PresetCondition("moving", "Truck moving", s => s.SpeedMph > 1),
        };

        /// <summary>True if the step should run now. No truck data yet = conditions fail safe (skip).</summary>
        public static bool ConditionMet(string condition, TruckState state)
        {
            if (string.IsNullOrEmpty(condition)) return true;
            if (state == null) return false;
            var parts = condition.Split(':');
            var c = Conditions.FirstOrDefault(x => x.Flag == parts[0]);
            if (c == null) return true;
            var wantOn = parts.Length < 2 || parts[1] == "on";
            return c.Test(state) == wantOn;
        }

        public static string Describe(PresetStep s)
        {
            var label = Catalog.Find(s.Action)?.Label ?? s.Action;
            var text = s.Kind switch
            {
                StepKind.Tap => $"Tap {label}",
                StepKind.Hold => $"Hold {label} for {s.Ms} ms",
                StepKind.Down => $"Press down {label}",
                StepKind.Up => $"Release {label}",
                StepKind.Wait => $"Wait {s.Ms} ms",
                _ => "?",
            };
            if (!string.IsNullOrEmpty(s.Condition))
            {
                var parts = s.Condition.Split(':');
                var c = Conditions.FirstOrDefault(x => x.Flag == parts[0]);
                if (c != null) text += $"  (only if {c.Label.ToLowerInvariant()} is {(parts.Length > 1 ? parts[1] : "on")})";
            }
            return text;
        }

        /// <summary>Gives a preset the lowest free key/dial slot.</summary>
        public static void AssignSlot(Preset p, IEnumerable<Preset> all)
        {
            var used = all.Where(x => x.Id != p.Id && x.Kind == p.Kind).Select(x => x.Slot).ToHashSet();
            if (p.Slot > 0 && !used.Contains(p.Slot)) return;
            var max = p.IsDial ? DialSlots : ButtonSlots;
            for (int i = 1; i <= max; i++)
                if (!used.Contains(i)) { p.Slot = i; return; }
            p.Slot = 0;   // all slots used: still works on the HaulDeck Layout page
        }

        // ---------------- starter templates ----------------

        private static PresetStep Tap(string a, string cond = "") => new PresetStep { Kind = StepKind.Tap, Action = a, Condition = cond };
        private static PresetStep Hold(string a, int ms, string cond = "") => new PresetStep { Kind = StepKind.Hold, Action = a, Ms = ms, Condition = cond };
        private static PresetStep Down(string a) => new PresetStep { Kind = StepKind.Down, Action = a };
        private static PresetStep Up(string a) => new PresetStep { Kind = StepKind.Up, Action = a };
        private static PresetStep Wait(int ms) => new PresetStep { Kind = StepKind.Wait, Ms = ms };

        public static Preset[] Templates() => new[]
        {
            new Preset { Name = "Siren", Repeat = true, Steps = { Hold("horn", 450), Hold("air_horn", 450) } },
            new Preset { Name = "Raise all", Steps =
            {
                Down("susp_front_up"), Down("susp_rear_up"), Down("trailer_susp_up"), Wait(3000),
                Up("susp_front_up"), Up("susp_rear_up"), Up("trailer_susp_up"),
            } },
            new Preset { Name = "Lower all", Steps =
            {
                Down("susp_front_down"), Down("susp_rear_down"), Down("trailer_susp_down"), Wait(3000),
                Up("susp_front_down"), Up("susp_rear_down"), Up("trailer_susp_down"),
            } },
            new Preset { Name = "Start up", Steps =
            {
                Tap("electric", "electric:off"), Wait(400), Hold("engine", 1800, "engine:off"), Wait(500), Tap("lights", "lights:off"),
            } },
            new Preset { Name = "Park & shut down", Steps =
            {
                Tap("parking_brake", "parking_brake:off"), Wait(300), Tap("hazards", "hazards:on"),
                Tap("cruise", "cruise:on"), Wait(300), Tap("engine", "engine:on"),
            } },
            new Preset { Name = "Cruise dial", Kind = "dial", Right = { Tap("cruise_up") }, Left = { Tap("cruise_down") }, Press = { Tap("cruise") } },
            new Preset { Name = "Retarder dial", Kind = "dial", Right = { Tap("retarder_up") }, Left = { Tap("retarder_down") }, Press = { Tap("engine_brake") } },
        };
    }
}
