using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Npgsql;
using NpgsqlTypes;
using Offbeat.Core.Training;
using Offbeat.Server.Auth;

namespace Offbeat.Server.Plans
{
    /// <summary>A plan to publish: the plan's JSON as the client writes it.</summary>
    public sealed record PlanSubmission(JsonElement Plan);

    public sealed record PublishedPlan(string Code);

    /// <summary>A published plan: its JSON (for the client to read and check), who published it, and when.</summary>
    public sealed record SharedPlan(string Code, JsonElement Plan, string Author, DateTimeOffset PublishedAt);

    [System.Text.Json.Serialization.JsonSourceGenerationOptions(PropertyNamingPolicy = System.Text.Json.Serialization.JsonKnownNamingPolicy.CamelCase)]
    [System.Text.Json.Serialization.JsonSerializable(typeof(PlanSubmission))]
    [System.Text.Json.Serialization.JsonSerializable(typeof(PublishedPlan))]
    [System.Text.Json.Serialization.JsonSerializable(typeof(SharedPlan))]
    internal sealed partial class PlanJsonContext : System.Text.Json.Serialization.JsonSerializerContext
    {
    }

    /// <summary>Publishing training plans under short codes, and fetching them.</summary>
    internal static class PlanEndpoints
    {
        /// <summary>Plans a player can publish in a day.</summary>
        public const int PER_PLAYER_PER_DAY = 20;

        /// <summary>The largest plan JSON taken: above the largest valid plan (see <c>TrainingPlan.MAX_TOTAL_ITEMS</c>).</summary>
        public const int MAX_PLAN_BYTES = 512 * 1024;

        public static void Map(IEndpointRouteBuilder app)
        {
            app.MapPost("/v1/plans", publish).RequireRateLimiting(RateLimits.READS)
               .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MAX_PLAN_BYTES + 1024));
            app.MapGet("/v1/plans/{code}", fetch).RequireRateLimiting(RateLimits.READS);
        }

        private static async Task<IResult> publish(PlanSubmission submission, HttpContext context, NpgsqlDataSource database, CancellationToken cancellation)
        {
            var player = await Sessions.AuthenticateAsync(context, database, cancellation).ConfigureAwait(false);
            if (player == null)
                return Results.Unauthorized();

            await using (var recent = database.CreateCommand("SELECT count(*) FROM shared_plans WHERE user_id = $1 AND created_at > now() - interval '1 day'"))
            {
                recent.Parameters.Add(new NpgsqlParameter { Value = player.Id });
                if ((long)(await recent.ExecuteScalarAsync(cancellation).ConfigureAwait(false))! >= PER_PLAYER_PER_DAY)
                    return Results.Problem("That's a lot of plans for one day. Try again tomorrow.", statusCode: StatusCodes.Status429TooManyRequests);
            }

            // Only valid plans, stored as Offbeat writes them (seeds cleared): never the client's text as given.
            if (submission.Plan.ValueKind != JsonValueKind.Object)
                return Results.Problem("No plan.", statusCode: StatusCodes.Status400BadRequest);

            TrainingPlan plan;
            try
            {
                string raw = submission.Plan.GetRawText();
                if (raw.Length > MAX_PLAN_BYTES)
                    return Results.Problem("That plan is too large.", statusCode: StatusCodes.Status413PayloadTooLarge);
                plan = PlanShare.WithoutSeeds(PlanJson.Deserialize(raw));
            }
            catch (Exception e) when (e is FormatException or InvalidOperationException)
            {
                return Results.Problem(e.Message, statusCode: StatusCodes.Status400BadRequest);
            }

            // Codes are random; a clash is astronomically unlikely, but just try another.
            for (int attempt = 0; attempt < 5; attempt++)
            {
                string code = PlanShare.NewPublishedCode();
                await using var insert = database.CreateCommand("INSERT INTO shared_plans (code, user_id, name, plan) VALUES ($1, $2, $3, $4) ON CONFLICT DO NOTHING");
                insert.Parameters.Add(new NpgsqlParameter { Value = code });
                insert.Parameters.Add(new NpgsqlParameter { Value = player.Id });
                insert.Parameters.Add(new NpgsqlParameter { Value = plan.Name });
                insert.Parameters.Add(new NpgsqlParameter { Value = PlanJson.Serialize(plan), NpgsqlDbType = NpgsqlDbType.Jsonb });
                if (await insert.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false) == 1)
                    return Results.Ok(new PublishedPlan(code));
            }

            return Results.Problem("Couldn't find a free code. Try again.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        private static async Task<IResult> fetch(string code, NpgsqlDataSource database, CancellationToken cancellation)
        {
            if (!PlanShare.IsPublishedCode(code, out string normalised))
                return Results.Problem("That isn't a plan code.", statusCode: StatusCodes.Status400BadRequest);

            await using var command = database.CreateCommand("""
                SELECT p.plan::text, u.username, p.created_at FROM shared_plans p JOIN users u ON u.id = p.user_id
                WHERE p.code = $1 AND NOT p.hidden AND NOT u.banned
                """);
            command.Parameters.Add(new NpgsqlParameter { Value = normalised });
            await using var reader = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellation).ConfigureAwait(false))
                return Results.Problem("No plan has that code.", statusCode: StatusCodes.Status404NotFound);

            using var plan = JsonDocument.Parse(reader.GetString(0));
            return Results.Ok(new SharedPlan(normalised, plan.RootElement.Clone(), reader.GetString(1), reader.GetFieldValue<DateTimeOffset>(2)));
        }
    }
}
