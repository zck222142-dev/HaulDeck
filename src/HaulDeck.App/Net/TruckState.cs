using System.Text.Json;

namespace HaulDeck.Net
{
    /// <summary>Parsed form of the game plugin's "state" message.</summary>
    public sealed class TruckState
    {
        public string Game { get; set; } = "";
        public bool SdkActive { get; set; }
        public bool Paused { get; set; }
        public float Speed { get; set; }        // m/s
        public float Cruise { get; set; }       // m/s, 0 = off
        public bool ParkingBrake { get; set; }
        public bool Engine { get; set; }
        public bool Electric { get; set; }
        public bool Wipers { get; set; }
        public bool LightParking { get; set; }
        public bool LowBeam { get; set; }
        public bool HighBeam { get; set; }
        public bool Beacon { get; set; }
        public bool BlinkerLeft { get; set; }
        public bool BlinkerRight { get; set; }
        public bool Hazards { get; set; }
        public bool DiffLock { get; set; }
        public bool LiftAxle { get; set; }
        public bool TrailerLiftAxle { get; set; }
        public bool TrailerConnected { get; set; }
        public float Fuel { get; set; }
        public float FuelRange { get; set; }

        // Map (game plugin 0.4.0+)
        public double X { get; set; }            // metres, east
        public double Z { get; set; }            // metres, south
        public float Heading { get; set; }       // 0..1, 0 = north, counter-clockwise
        public float NavDistance { get; set; }   // metres left on the GPS route
        public float NavTime { get; set; }       // seconds left on the GPS route
        public float SpeedLimit { get; set; }    // m/s, 0 = none
        public int JobsDone { get; set; }
        public JobInfo Job { get; set; }

        public float SpeedMph => System.Math.Abs(Speed) * 2.23694f;
        public float SpeedKph => System.Math.Abs(Speed) * 3.6f;

        private static readonly JsonSerializerOptions Opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

        public static TruckState Parse(string json)
        {
            try { return JsonSerializer.Deserialize<TruckState>(json, Opts); }
            catch { return null; }
        }
    }

    public sealed class JobInfo
    {
        public string From { get; set; } = "";
        public string To { get; set; } = "";
        public string FromCompany { get; set; } = "";
        public string ToCompany { get; set; } = "";
        public string Cargo { get; set; } = "";
    }
}
