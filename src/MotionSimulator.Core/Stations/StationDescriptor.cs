namespace MotionSimulator.Core.Stations
{
    public sealed class StationDescriptor
    {
        public StationDescriptor(StationId id, string displayName, int lanes)
        {
            Id = id;
            DisplayName = displayName;
            Lanes = lanes;
        }

        public StationId Id { get; private set; }

        public string DisplayName { get; private set; }

        public int Lanes { get; private set; }
    }
}
