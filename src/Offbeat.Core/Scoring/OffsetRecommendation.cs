using System;

namespace Offbeat.Core.Scoring
{
    /// <summary>The osu! client a recommendation is for.</summary>
    public enum OsuClient
    {
        /// <summary>osu! (stable): Options › Audio › Universal offset.</summary>
        Stable,

        /// <summary>osu!(lazer): Settings › Audio › Audio offset.</summary>
        Lazer,
    }

    /// <summary>
    /// Turns a measured mean hit error into the value to type into osu!, with each client's sign convention and built-in
    /// timing correction handled.
    /// </summary>
    /// <remarks>
    /// <para>Hit error here is tap time minus beat time: positive means the player taps late.</para>
    /// <para>
    /// <b>Sign.</b> osu! (stable): per the osu! wiki (Offset/Universal_offset), positive universal offset moves gameplay
    /// elements earlier and negative moves them later; a late tapper needs them later, so a negative offset. osu!(lazer):
    /// its own suggestion is the current offset minus the median hit error
    /// (SessionAverageHitErrorTracker.DataPoint.SuggestedGlobalAudioOffset = GlobalAudioOffset − AverageHitError), with hit
    /// error = hit time − object time (JudgementResult.TimeOffset); positive offset makes hit objects appear earlier
    /// (FramedOffsetClock: "a positive offset will move time forward").
    /// </para>
    /// <para>
    /// <b>Built-in correction.</b> Offbeat measures against the moment a click leaves BASS (its playback position). On
    /// Windows, lazer adds <see cref="WINDOWS_PLATFORM_OFFSET_MS"/> on top of the user's setting
    /// (FramedBeatmapClock.updatePlatformOffset, platformOffsetClock), because "audio timings in general with newer BASS
    /// versions don't match stable". With the user's offset at <c>o</c>, lazer judges a beat <c>o + 15</c> ms ahead of the
    /// same playback position, so a player <c>X</c> ms late in Offbeat is <c>X + o + 15</c> ms late in lazer: the setting that
    /// zeroes that is <c>−X − 15</c>.
    /// </para>
    /// <para>
    /// For stable the same −15 ms is applied: lazer adds that correction precisely so that it matches stable's timing, which
    /// means stable at offset 0 behaves like the current BASS position plus 15 ms. That is inferred from lazer's source, not
    /// measured in stable; the results screen asks players to sanity-check it against lazer's own suggestion.
    /// </para>
    /// <para>
    /// Both assume each client's default audio output: lazer's experimental WASAPI mode (which changes the platform offset)
    /// and stable's audio compatibility mode (higher latency) off.
    /// </para>
    /// <para>
    /// osu! (stable)'s per-beatmap <em>local</em> offset runs the opposite way (positive = later): it isn't what this
    /// recommends, and the results screen says so.
    /// </para>
    /// </remarks>
    public static class OffsetRecommendation
    {
        /// <summary>
        /// osu!(lazer)'s built-in timing correction on Windows (osu.Game.Beatmaps.FramedBeatmapClock.WINDOWS_BASE_AUDIO_OFFSET,
        /// applied through the platform offset clock with experimental WASAPI off).
        /// </summary>
        public const int WINDOWS_PLATFORM_OFFSET_MS = 15;

        /// <summary>
        /// Recommendations are clamped to ± this. A larger offset means something unusual (e.g. Bluetooth audio's latency):
        /// the results screen points it out rather than recommending it.
        /// </summary>
        public const int LIMIT_MS = 300;

        /// <summary>The offset to set, in whole milliseconds, for a mean hit error of <paramref name="meanErrorNanos"/>.</summary>
        public static int For(OsuClient client, double meanErrorNanos)
        {
            if (!double.IsFinite(meanErrorNanos))
                throw new ArgumentOutOfRangeException(nameof(meanErrorNanos), meanErrorNanos, "Mean error must be finite.");

            // Kept per client so a divergence in either client's convention is a one-line change with its own test.
            double ms = client switch
            {
                OsuClient.Stable => -meanErrorNanos / 1e6 - WINDOWS_PLATFORM_OFFSET_MS,
                OsuClient.Lazer => -meanErrorNanos / 1e6 - WINDOWS_PLATFORM_OFFSET_MS,
                _ => throw new ArgumentOutOfRangeException(nameof(client), client, null),
            };

            return (int)Math.Clamp(Math.Round(ms, MidpointRounding.AwayFromZero), -LIMIT_MS, LIMIT_MS);
        }

        /// <summary>
        /// Whether a mean error can be trusted as an offset at the test's tempo. Taps are matched to the nearest beat, so an
        /// error near half a beat may really be a whole beat further (e.g. wireless audio's 200 ms delay at 200 BPM reads as
        /// −100 ms): beyond 30% of a beat, or at the clamp, it isn't recommended.
        /// </summary>
        public static bool IsReliable(double meanErrorNanos, double beatIntervalNanos) =>
            double.IsFinite(meanErrorNanos)
            && Math.Abs(meanErrorNanos) < 0.3 * beatIntervalNanos
            && Math.Abs(For(OsuClient.Stable, meanErrorNanos)) < LIMIT_MS;
    }
}
