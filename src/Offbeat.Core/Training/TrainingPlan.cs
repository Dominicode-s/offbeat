using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Offbeat.Core.Drills;

namespace Offbeat.Core.Training
{
    /// <summary>What a drill in a session should reach. Either part may be left out.</summary>
    /// <param name="MaxUnstableRate">UR at or under this.</param>
    /// <param name="MinAccuracy">Accuracy (0 to 1) at or over this.</param>
    public sealed record PlanTarget(double? MaxUnstableRate = null, double? MinAccuracy = null)
    {
        /// <summary>Whether a finished run meets it (a stopped run never does).</summary>
        public bool IsMetBy(DrillSummary run)
        {
            ArgumentNullException.ThrowIfNull(run);
            return run.Completed
                   && (MaxUnstableRate is not double ur || run.UnstableRate <= ur)
                   && (MinAccuracy is not double accuracy || run.Accuracy >= accuracy);
        }

        public string Describe() => (MaxUnstableRate, MinAccuracy) switch
        {
            (double ur, double acc) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"UR ≤ {ur:0}, accuracy ≥ {acc * 100:0.#}%"),
            (double ur, null) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"UR ≤ {ur:0}"),
            (null, double acc) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"accuracy ≥ {acc * 100:0.#}%"),
            _ => "no target",
        };
    }

    /// <summary>One drill in a session: played <see cref="Sets"/> times, aiming for <see cref="Target"/>.</summary>
    public sealed record PlanItem(DrillSpec Drill, int Sets = 1, PlanTarget? Target = null);

    /// <summary>A day's training: drills in order.</summary>
    public sealed record PlanSession(string Name, IReadOnlyList<PlanItem> Items)
    {
        public bool Equals(PlanSession? other) => other is not null && Name == other.Name && Items.SequenceEqual(other.Items);

        public override int GetHashCode() => HashCode.Combine(Name, Items.Count);
    }

    /// <summary>A training plan: sessions done one after another, at the player's pace (a session a day at most).</summary>
    public sealed record TrainingPlan(string Name, string Description, IReadOnlyList<PlanSession> Sessions)
    {
        public const int CURRENT_VERSION = 1;
        public const int MAX_SESSIONS = 200;
        public const int MAX_ITEMS = 20;
        public const int MAX_SETS = 20;

        /// <summary>Drills in the whole plan: keeps every valid plan small enough to share and publish.</summary>
        public const int MAX_TOTAL_ITEMS = 600;

        /// <summary>The plan format version, for sharing.</summary>
        [JsonRequired]
        public int Version { get; init; } = CURRENT_VERSION;

        public bool Equals(TrainingPlan? other) =>
            other is not null && Name == other.Name && Description == other.Description && Version == other.Version && Sessions.SequenceEqual(other.Sessions);

        public override int GetHashCode() => HashCode.Combine(Name, Sessions.Count);

        /// <summary>Checks it can be trained with.</summary>
        /// <exception cref="ArgumentException">It can't; the message says why.</exception>
        public void Validate()
        {
            if (Version is < 1 or > CURRENT_VERSION)
                throw new ArgumentException($"Unknown plan version {Version}.", nameof(Version));
            if (string.IsNullOrWhiteSpace(Name) || Name.Length > 60)
                throw new ArgumentException("A plan needs a name of up to 60 characters.", nameof(Name));
            if ((Description?.Length ?? 0) > 500)
                throw new ArgumentException("Keep the description to 500 characters.", nameof(Description));
            if (Sessions is null || Sessions.Count is 0 or > MAX_SESSIONS)
                throw new ArgumentException($"A plan has 1 to {MAX_SESSIONS} sessions.", nameof(Sessions));

            if (Sessions.Sum(s => s?.Items?.Count ?? 0) > MAX_TOTAL_ITEMS)
                throw new ArgumentException($"A plan has at most {MAX_TOTAL_ITEMS} drills in all.", nameof(Sessions));

            foreach (var session in Sessions)
            {
                // Null checks for plans read from JSON, where anything can be null.
                if (session is null)
                    throw new ArgumentException("A session is missing.", nameof(Sessions));
                if (string.IsNullOrWhiteSpace(session.Name) || session.Name.Length > 60)
                    throw new ArgumentException("Every session needs a name of up to 60 characters.", nameof(Sessions));
                if (session.Items is null || session.Items.Count is 0 or > MAX_ITEMS)
                    throw new ArgumentException($"\"{session.Name}\" needs 1 to {MAX_ITEMS} drills.", nameof(Sessions));

                foreach (var item in session.Items)
                {
                    if (item?.Drill is null)
                        throw new ArgumentException($"A drill in \"{session.Name}\" is missing.", nameof(Sessions));
                    item.Drill.Validate();
                    if (item.Sets is < 1 or > MAX_SETS)
                        throw new ArgumentException($"Sets run from 1 to {MAX_SETS}.", nameof(Sessions));
                    if (item.Target != null && item.Drill is SpeedTestDrill)
                        throw new ArgumentException("A speed test is scored on taps per second: it can't have an accuracy or UR target.", nameof(Sessions));
                    if (item.Target is { MaxUnstableRate: < 0 or > 1000 } or { MinAccuracy: < 0 or > 1 })
                        throw new ArgumentException("A target is out of range.", nameof(Sessions));
                }
            }
        }
    }

    /// <summary>Reads and writes plans as JSON (drills in the same format as <see cref="DrillJson"/>).</summary>
    public static class PlanJson
    {
        public static string Serialize(TrainingPlan plan) => JsonSerializer.Serialize(plan, PlanJsonContext.Default.TrainingPlan);

        /// <exception cref="FormatException">It isn't a valid plan.</exception>
        public static TrainingPlan Deserialize(string json)
        {
            try
            {
                var plan = JsonSerializer.Deserialize(json, PlanJsonContext.Default.TrainingPlan) ?? throw new FormatException("No plan.");
                plan.Validate();
                return plan;
            }
            catch (Exception e) when (e is JsonException or NotSupportedException or ArgumentException)
            {
                throw new FormatException($"Not a valid plan: {e.Message}", e);
            }
        }
    }

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true,
        RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true, AllowOutOfOrderMetadataProperties = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(TrainingPlan))]
    internal sealed partial class PlanJsonContext : JsonSerializerContext
    {
    }
}
