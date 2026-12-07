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
    /// Turns a measured mean hit error into the value to type into osu!, with each client's sign convention handled.
    /// </summary>
    /// <remarks>
    /// <para>Hit error here is tap time minus beat time: positive means the player taps late.</para>
    /// <para>
    /// osu! (stable): per the osu! wiki (Offset/Universal_offset), positive universal offset moves gameplay elements
    /// earlier and negative moves them later. A player who taps late needs gameplay judged later, so a negative offset.
    /// </para>
    /// <para>
    /// osu!(lazer): the suggested global audio offset is the current offset minus the median hit error
    /// (SessionAverageHitErrorTracker.DataPoint.SuggestedGlobalAudioOffset = GlobalAudioOffset − AverageHitError), with
    /// hit error = hit time − object time (JudgementResult.TimeOffset). Positive offset makes hit objects appear earlier.
    /// </para>
    /// <para>
    /// Both come to the same number: <c>−mean</c>, measured from a zero offset. This assumes osu!'s audio output path has the
    /// same latency as Offbeat's, which holds for default settings (both play through BASS on Windows' shared-mode audio).
    /// </para>
    /// <para>
    /// osu! (stable)'s per-beatmap <em>local</em> offset runs the opposite way (positive = later): it isn't what this
    /// recommends, and the results screen says so.
    /// </para>
    /// </remarks>
    public static class OffsetRecommendation
    {
        /// <summary>
        /// Recommendations are clamped to ± this. A larger offset means something unusual (e.g. Bluetooth audio's latency)
        /// that the results screen should point out rather than recommend.
        /// </summary>
        public const int LIMIT_MS = 300;

        /// <summary>The offset to set, in whole milliseconds, for a mean hit error of <paramref name="meanErrorNanos"/>.</summary>
        public static int For(OsuClient client, double meanErrorNanos)
        {
            if (!double.IsFinite(meanErrorNanos))
                throw new ArgumentOutOfRangeException(nameof(meanErrorNanos), meanErrorNanos, "Mean error must be finite.");

            // Both clients: tapping late (positive error) needs a negative offset. Kept per client so a future divergence
            // in either client's convention is a one-line change with its own test.
            double ms = client switch
            {
                OsuClient.Stable => -meanErrorNanos / 1e6,
                OsuClient.Lazer => -meanErrorNanos / 1e6,
                _ => throw new ArgumentOutOfRangeException(nameof(client), client, null),
            };

            return (int)Math.Clamp(Math.Round(ms, MidpointRounding.AwayFromZero), -LIMIT_MS, LIMIT_MS);
        }
    }
}
