using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using Offbeat.Core.Drills;

namespace Offbeat.Game.Store
{
    /// <summary>A drill the player saved under a name.</summary>
    public sealed record DrillPreset(long Id, string Name, DrillSpec Spec);

    /// <summary>The player's saved drill settings.</summary>
    public sealed class PresetStore
    {
        public const int MAX_NAME_LENGTH = 40;

        private readonly LocalDatabase database;

        public PresetStore(LocalDatabase database)
        {
            this.database = database ?? throw new ArgumentNullException(nameof(database));
        }

        public bool IsAvailable => database.Version >= 4;

        /// <summary>Every preset, oldest first. Unreadable ones (from a newer Offbeat) are left out.</summary>
        public IReadOnlyList<DrillPreset> All() => !IsAvailable ? Array.Empty<DrillPreset>() : database.Use(c =>
        {
            using var command = c.CreateCommand();
            command.CommandText = "SELECT id, name, spec FROM drill_presets ORDER BY created_at, id";
            using var r = command.ExecuteReader();

            var presets = new List<DrillPreset>();
            while (r.Read())
            {
                try
                {
                    presets.Add(new DrillPreset(r.GetInt64(0), r.GetString(1), DrillJson.Deserialize(r.GetString(2))));
                }
                catch (FormatException)
                {
                }
            }

            return presets;
        });

        /// <summary>Saves a drill (its seed isn't kept: each play gets a new one).</summary>
        /// <exception cref="ArgumentException">The name is empty, too long or already used, or the drill isn't valid.</exception>
        public DrillPreset Save(string name, DrillSpec spec)
        {
            ArgumentNullException.ThrowIfNull(spec);
            name = (name ?? string.Empty).Trim();

            if (name.Length == 0)
                throw new ArgumentException("A preset needs a name.", nameof(name));
            if (name.Length > MAX_NAME_LENGTH)
                throw new ArgumentException($"Keep the name to {MAX_NAME_LENGTH} characters.", nameof(name));
            if (!IsAvailable)
                throw new InvalidOperationException("Progress storage isn't available this session.");

            spec.Validate();
            var stored = spec with { Seed = 0 };

            try
            {
                long id = database.Use(c =>
                {
                    using var command = c.CreateCommand();
                    command.CommandText = "INSERT INTO drill_presets (name, spec, created_at) VALUES ($name, $spec, $at) RETURNING id";
                    command.Parameters.AddWithValue("$name", name);
                    command.Parameters.AddWithValue("$spec", DrillJson.Serialize(stored));
                    command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                    return (long)command.ExecuteScalar()!;
                });

                return new DrillPreset(id, name, stored);
            }
            catch (SqliteException e) when (e.SqliteExtendedErrorCode == 2067) // SQLITE_CONSTRAINT_UNIQUE
            {
                throw new ArgumentException($"There's already a preset called \"{name}\".", nameof(name), e);
            }
        }

        public void Delete(DrillPreset preset)
        {
            ArgumentNullException.ThrowIfNull(preset);
            if (!IsAvailable)
                return;

            database.Use(c =>
            {
                using var command = c.CreateCommand();
                command.CommandText = "DELETE FROM drill_presets WHERE id = $id";
                command.Parameters.AddWithValue("$id", preset.Id);
                return command.ExecuteNonQuery();
            });
        }
    }
}
