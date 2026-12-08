using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Npgsql;
using Offbeat.Core.Drills;
using Offbeat.Server.Runs;

namespace Offbeat.Server.Challenges
{
    /// <summary>This week's challenge: a ranked drill, and when its week ends.</summary>
    public sealed record Challenge(RankedDrill Drill, DateTimeOffset StartsAt, DateTimeOffset EndsAt);

    /// <summary>
    /// A new challenge every week (Monday 00:00 UTC to the next): a drill from a rotation of ones that use their seed, with a
    /// seed made from the week, so everyone plays the same new notes. It's made the first time anyone asks for it, and is
    /// ranked only while its week runs; its leaderboard stays readable after.
    /// </summary>
    internal static class Weekly
    {
        /// <summary>A Monday: week 0.</summary>
        private static readonly DateTimeOffset epoch = new DateTimeOffset(2026, 1, 5, 0, 0, 0, TimeSpan.Zero);

        /// <summary>Drills whose notes depend on the seed, so each week is new. Never reorder: past weeks are made from it.</summary>
        internal static readonly DrillSpec[] ROTATION =
        {
            new RhythmDrill { Bpm = 150, Beats = 64, Snaps = RhythmSnaps.Half | RhythmSnaps.Third | RhythmSnaps.Quarter | RhythmSnaps.Rest },
            new GallopDrill { Bpm = 185, Pattern = GallopPattern.CutStream, Beats = 64 },
            new BurstDrill { Bpm = 200, BurstSize = 7, SizeVariation = 3, GapQuarters = 2, Bursts = 24 },
            new RhythmDrill { Bpm = 170, Beats = 48, Snaps = RhythmSnaps.Half | RhythmSnaps.Quarter | RhythmSnaps.Sixth },
        };

        public const double OVERALL_DIFFICULTY = 8;

        /// <summary>The week <paramref name="now"/> falls in: its number (from 5 January 2026) and start.</summary>
        internal static (long Number, DateTimeOffset Start) WeekOf(DateTimeOffset now)
        {
            long number = (long)Math.Floor((now.ToUniversalTime() - epoch).TotalDays / 7);
            return (number, epoch.AddDays(7 * number));
        }

        /// <summary>The drill for a week: the rotation's next, with a seed of its own.</summary>
        internal static DrillSpec DrillFor(long week)
        {
            ulong state = (ulong)week;
            ulong seed = DrillRandom.SplitMix64(ref state);
            return ROTATION[(int)(((week % ROTATION.Length) + ROTATION.Length) % ROTATION.Length)] with { Seed = seed };
        }

        public static void Map(IEndpointRouteBuilder app) => app.MapGet("/v1/challenges/current", current).RequireRateLimiting(RateLimits.READS);

        private static async Task<IResult> current(NpgsqlDataSource database, CancellationToken cancellation) =>
            Results.Ok(await EnsureCurrentAsync(database, null, cancellation).ConfigureAwait(false));

        /// <summary>This week's challenge, made now if nobody's asked for it yet (once, however many ask at the same moment).</summary>
        /// <param name="database">The database.</param>
        /// <param name="now">When "now" is; by default the database's clock, the same one that decides which drills take runs.</param>
        /// <param name="cancellation">Cancels it.</param>
        public static async Task<Challenge> EnsureCurrentAsync(NpgsqlDataSource database, DateTimeOffset? now, CancellationToken cancellation)
        {
            await using var connection = await database.OpenConnectionAsync(cancellation).ConfigureAwait(false);

            if (now == null)
            {
                await using var clock = new NpgsqlCommand("SELECT now()", connection);
                await using var reader = await clock.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
                await reader.ReadAsync(cancellation).ConfigureAwait(false);
                now = reader.GetFieldValue<DateTimeOffset>(0);
            }

            var (week, start) = WeekOf(now.Value);
            var end = start.AddDays(7);

            // Almost always it exists already: no lock needed to find it.
            if (await findAsync(connection, null, start, cancellation).ConfigureAwait(false) is Challenge found)
                return found;

            await using var transaction = await connection.BeginTransactionAsync(cancellation).ConfigureAwait(false);

            // One maker at a time ("OBWK").
            await using (var lockCommand = new NpgsqlCommand("SELECT pg_advisory_xact_lock(1329747787)", connection, transaction))
                await lockCommand.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);

            Challenge? existing = await findAsync(connection, transaction, start, cancellation).ConfigureAwait(false);
            if (existing != null)
            {
                await transaction.CommitAsync(cancellation).ConfigureAwait(false);
                return existing;
            }

            var spec = DrillFor(week);
            string title = $"Weekly challenge · {spec.Describe()} · week of {start.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}";

            long drillId;
            await using (var insert = new NpgsqlCommand("INSERT INTO drills (title, spec, od, ranked) VALUES ($1, $2::jsonb, $3, true) RETURNING id", connection, transaction))
            {
                insert.Parameters.Add(new NpgsqlParameter { Value = title });
                insert.Parameters.Add(new NpgsqlParameter { Value = DrillJson.Serialize(spec) });
                insert.Parameters.Add(new NpgsqlParameter { Value = OVERALL_DIFFICULTY });
                drillId = (long)(await insert.ExecuteScalarAsync(cancellation).ConfigureAwait(false))!;
            }

            await using (var challenge = new NpgsqlCommand("INSERT INTO challenges (drill_id, starts_at, ends_at) VALUES ($1, $2, $3)", connection, transaction))
            {
                challenge.Parameters.Add(new NpgsqlParameter { Value = drillId });
                challenge.Parameters.Add(new NpgsqlParameter { Value = start });
                challenge.Parameters.Add(new NpgsqlParameter { Value = end });
                await challenge.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
            }

            var made = (await findAsync(connection, transaction, start, cancellation).ConfigureAwait(false))!;
            await transaction.CommitAsync(cancellation).ConfigureAwait(false);
            return made;
        }

        private static async Task<Challenge?> findAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, DateTimeOffset start, CancellationToken cancellation)
        {
            await using var command = new NpgsqlCommand("""
                SELECT d.id, d.title, d.spec::text, d.od, c.starts_at, c.ends_at
                FROM challenges c JOIN drills d ON d.id = c.drill_id WHERE c.starts_at = $1
                """, connection, transaction);
            command.Parameters.Add(new NpgsqlParameter { Value = start });
            await using var reader = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellation).ConfigureAwait(false))
                return null;

            using var spec = JsonDocument.Parse(reader.GetString(2));
            return new Challenge(new RankedDrill(reader.GetInt64(0), reader.GetString(1), spec.RootElement.Clone(), reader.GetDouble(3)),
                reader.GetFieldValue<DateTimeOffset>(4), reader.GetFieldValue<DateTimeOffset>(5));
        }
    }

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(Challenge))]
    internal sealed partial class ChallengeJsonContext : JsonSerializerContext
    {
    }
}
