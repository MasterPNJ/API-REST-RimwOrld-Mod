using System;
using System.Security.Cryptography;
using UnityEngine;
using Verse;

namespace ARROM
{
    public class ARROM_Mod : Mod
    {
        public static ARROM_Settings Settings;

        public ARROM_Mod(ModContentPack content) : base(content)
        {
            Settings = GetSettings<ARROM_Settings>();
        }

        public override string SettingsCategory() => "ARROM";

        public override void DoSettingsWindowContents(Rect inRect)
        {
            Listing_Standard list = new Listing_Standard();
            list.Begin(inRect);

            list.Label("ARROM.ServerPortLabel".Translate());
            string bufferPort = Settings.serverPort.ToString();
            list.TextFieldNumeric(ref Settings.serverPort, ref bufferPort, 1, 65535);

            list.Gap();

            list.Label("ARROM.RefreshIntervalLabel".Translate());
            string bufferRefresh = Settings.refreshIntervalTicks.ToString();
            list.TextFieldNumeric(ref Settings.refreshIntervalTicks, ref bufferRefresh, 1);

            list.Gap();

            list.Label("Intervalle de rafraîchissement du cache en pause (secondes temps réel)");
            string bufferRealtime = Settings.refreshIntervalRealtimeSeconds.ToString("F1");
            list.TextFieldNumeric(ref Settings.refreshIntervalRealtimeSeconds, ref bufferRealtime, 0.1f, 60f);


            list.GapLine();

            list.Label("Clé API (en-tête HTTP: X-ARROM-Key)");
            Settings.apiKey = list.TextEntry(Settings.apiKey ?? "");

            if (list.ButtonText("Générer une clé aléatoire"))
            {
                Settings.apiKey = GenerateApiKey(32);
            }

            list.Gap();

            list.End();
        }

        private static string GenerateApiKey(int bytesLen = 24)
        {
            var bytes = new byte[bytesLen];
            RandomNumberGenerator.Fill(bytes);
            return Convert.ToBase64String(bytes).TrimEnd('=');
        }

    }
}
