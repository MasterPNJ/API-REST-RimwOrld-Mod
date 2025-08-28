using Verse;

namespace ARROM
{
    public class ARROM_Settings : ModSettings
    {
        public int serverPort = 8765;
        public int refreshIntervalTicks = 300;
        public string apiKey = "change-me";
        public float refreshIntervalRealtimeSeconds = 2f;

        public override void ExposeData()
        {
            Scribe_Values.Look(ref serverPort, "serverPort", 8765);
            Scribe_Values.Look(ref refreshIntervalTicks, "refreshIntervalTicks", 300);
            Scribe_Values.Look(ref refreshIntervalRealtimeSeconds, "refreshIntervalRealtimeSeconds", 1f);
            Scribe_Values.Look(ref apiKey, "apiKey", "change-me");
        }
    }
}
