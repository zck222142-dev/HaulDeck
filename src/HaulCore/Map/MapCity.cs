namespace HaulCore.Map
{
    /// <summary>A named place on the map (from the game files, or learned from jobs).</summary>
    public sealed class MapCity
    {
        public string Name { get; set; } = "";
        public double X { get; set; }
        public double Z { get; set; }
    }
}
