using System;
using Offbeat.Core.Scoring;
using Offbeat.Game.Audio;
using Offbeat.Game.Store;
using osu.Framework.Logging;

namespace Offbeat.Game.Drills
{
    /// <summary>How drills are played outside the Drills screen's own settings: the profile's keys, and its offset when it can be trusted.</summary>
    public static class PlayerSetup
    {
        public const double DEFAULT_OD = 8;

        /// <summary>
        /// The profile's tapping keys, OD 8, metronome and hit sounds on, and the profile's measured offset if its last audio
        /// test was reliable and was measured on the output playing now (the same rules as the Drills screen).
        /// </summary>
        public static DrillSettings For(ProfileStore? profiles, AudioOutputMonitor? output)
        {
            var keys = DrillKeys.DEFAULT;
            long offset = 0;

            try
            {
                if (profiles?.IsAvailable == true)
                {
                    var profile = profiles.Current();
                    keys = DrillKeys.From(profiles.PreferredKeys(profile));

                    if (profiles.LatestAudioResult(profile) is OffsetResult latest
                        && OffsetRecommendation.IsReliable(latest.MeanNanos, 60e9 / latest.Bpm)
                        && !ProfileStore.NeedsRetest(latest, output?.Current.Value))
                        offset = (long)Math.Round(latest.MeanNanos);
                }
            }
            catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException or ArgumentException)
            {
                Logger.Error(e, "Couldn't read the profile's keys and offset.");
            }

            return new DrillSettings(DEFAULT_OD, Metronome: true, HitSounds: true, keys, offset, DisplayOffsetNanos: offset);
        }
    }
}
