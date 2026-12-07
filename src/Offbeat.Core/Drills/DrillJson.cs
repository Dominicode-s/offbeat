using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Offbeat.Core.Drills
{
    /// <summary>Reads and writes drill specs as JSON: how they're stored, shared and sent to the server.</summary>
    public static class DrillJson
    {
        public static string Serialize(DrillSpec spec) => JsonSerializer.Serialize(spec, DrillJsonContext.Default.DrillSpec);

        /// <summary>Reads a spec and checks it.</summary>
        /// <exception cref="FormatException">It isn't a valid drill spec.</exception>
        public static DrillSpec Deserialize(string json)
        {
            try
            {
                var spec = JsonSerializer.Deserialize(json, DrillJsonContext.Default.DrillSpec)
                           ?? throw new FormatException("No drill spec.");
                spec.Validate();
                return spec;
            }
            catch (Exception e) when (e is JsonException or NotSupportedException or ArgumentException)
            {
                throw new FormatException($"Not a valid drill spec: {e.Message}", e);
            }
        }
    }

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UseStringEnumConverter = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowOutOfOrderMetadataProperties = true)]
    [JsonSerializable(typeof(DrillSpec))]
    internal sealed partial class DrillJsonContext : JsonSerializerContext
    {
    }
}
