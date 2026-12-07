using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;
using Offbeat.Core.Scoring;

namespace Offbeat.Game.Store
{
    /// <summary>A named hardware setup ("Desk keyboard + headphones"): offsets differ between setups.</summary>
    public sealed record HardwareProfile(long Id, string Name, DateTimeOffset CreatedAt);

    /// <summary>The audio output an offset was measured on: changing it changes the offset.</summary>
    /// <param name="Id">A stable identifier for the physical endpoint (Windows endpoint ID), if known.</param>
    /// <param name="Name">The name shown to the player.</param>
    public sealed record AudioDeviceIdentity(string? Id, string Name);

    /// <summary>A saved offset test result.</summary>
    public sealed record OffsetResult(
        long Id,
        long ProfileId,
        DateTimeOffset CreatedAt,
        OffsetTestMode Mode,
        double Bpm,
        double MeanNanos,
        double MedianNanos,
        double StandardDeviationNanos,
        double UnstableRate,
        double ConfidenceHalfWidthNanos,
        int TapsUsed,
        int TapsCounted,
        bool Settled,
        int RecommendedStable,
        int RecommendedLazer,
        AudioDeviceIdentity? Device);

    /// <summary>Hardware profiles and their offset results in the local database.</summary>
    public sealed class ProfileStore
    {
        /// <summary>The profile created on first run, so there's always one to save to.</summary>
        public const string DEFAULT_PROFILE_NAME = "My setup";

        private const string current_profile_setting = "profile.current";

        private readonly LocalDatabase database;

        public ProfileStore(LocalDatabase database)
        {
            this.database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <summary>Whether profiles can be stored (false on the unmigrated last-resort database).</summary>
        public bool IsAvailable => database.Version >= 2;

        /// <summary>Whether what's stored only lasts this session (the database couldn't be opened, so a stand-in is used).</summary>
        public bool IsTemporary => database.IsTemporary;

        public IReadOnlyList<HardwareProfile> Profiles() => !IsAvailable ? Array.Empty<HardwareProfile>() : database.Use(c =>
        {
            using var command = c.CreateCommand();
            command.CommandText = "SELECT id, name, created_at FROM hardware_profiles ORDER BY created_at, id";
            using var reader = command.ExecuteReader();

            var profiles = new List<HardwareProfile>();
            while (reader.Read())
                profiles.Add(new HardwareProfile(reader.GetInt64(0), reader.GetString(1), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2))));
            return profiles;
        });

        /// <summary>Creates a profile.</summary>
        /// <exception cref="ArgumentException">The name is empty or already used (names are case-insensitive).</exception>
        public HardwareProfile Create(string name)
        {
            name = (name ?? string.Empty).Trim();
            if (name.Length == 0)
                throw new ArgumentException("A profile needs a name.", nameof(name));
            ensureAvailable();

            var now = DateTimeOffset.UtcNow;

            try
            {
                long id = database.Use(c =>
                {
                    using var command = c.CreateCommand();
                    command.CommandText = "INSERT INTO hardware_profiles (name, created_at) VALUES ($name, $at) RETURNING id";
                    command.Parameters.AddWithValue("$name", name);
                    command.Parameters.AddWithValue("$at", now.ToUnixTimeMilliseconds());
                    return (long)command.ExecuteScalar()!;
                });

                return new HardwareProfile(id, name, DateTimeOffset.FromUnixTimeMilliseconds(now.ToUnixTimeMilliseconds()));
            }
            catch (SqliteException e) when (e.SqliteExtendedErrorCode == 2067) // SQLITE_CONSTRAINT_UNIQUE
            {
                throw new ArgumentException($"There's already a profile called \"{name}\".", nameof(name), e);
            }
        }

        /// <summary>The profile the player last chose, creating the default one on first use.</summary>
        public HardwareProfile Current()
        {
            ensureAvailable();
            var profiles = Profiles();

            if (long.TryParse(database.GetSetting(current_profile_setting), out long id))
            {
                foreach (var p in profiles)
                {
                    if (p.Id == id)
                        return p;
                }
            }

            var chosen = profiles.Count > 0 ? profiles[0] : createDefault();
            SetCurrent(chosen);
            return chosen;
        }

        private HardwareProfile createDefault()
        {
            try
            {
                return Create(DEFAULT_PROFILE_NAME);
            }
            catch (ArgumentException)
            {
                // Another Offbeat made it first: use theirs.
                var profiles = Profiles();
                if (profiles.Count == 0)
                    throw;
                return profiles[0];
            }
        }

        public void SetCurrent(HardwareProfile profile)
        {
            ArgumentNullException.ThrowIfNull(profile);
            database.SetSetting(current_profile_setting, profile.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        /// <summary>The keys (Windows virtual-key codes) the player taps with on this setup, in their order. Empty if unset.</summary>
        public IReadOnlyList<ushort> PreferredKeys(HardwareProfile profile)
        {
            ArgumentNullException.ThrowIfNull(profile);
            if (!IsAvailable)
                return Array.Empty<ushort>();

            string stored = database.Use(c =>
            {
                using var command = c.CreateCommand();
                command.CommandText = "SELECT preferred_keys FROM hardware_profiles WHERE id = $id";
                command.Parameters.AddWithValue("$id", profile.Id);
                return command.ExecuteScalar() as string ?? string.Empty;
            });

            var keys = new List<ushort>();
            foreach (string part in stored.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                // Skip anything unreadable rather than failing: it's a preference, not data worth losing the profile over.
                if (ushort.TryParse(part, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out ushort key) && key != 0)
                    keys.Add(key);
            }

            return keys;
        }

        /// <summary>Sets the keys the player taps with on this setup.</summary>
        public void SetPreferredKeys(HardwareProfile profile, IEnumerable<ushort> keys)
        {
            ArgumentNullException.ThrowIfNull(profile);
            ArgumentNullException.ThrowIfNull(keys);
            ensureAvailable();

            string stored = string.Join(',', keys.Where(k => k != 0).Distinct().Select(k => k.ToString(System.Globalization.CultureInfo.InvariantCulture)));

            database.Use(c =>
            {
                using var command = c.CreateCommand();
                command.CommandText = "UPDATE hardware_profiles SET preferred_keys = $keys WHERE id = $id";
                command.Parameters.AddWithValue("$keys", stored);
                command.Parameters.AddWithValue("$id", profile.Id);
                return command.ExecuteNonQuery();
            });
        }

        /// <summary>Saves a finished offset test against <paramref name="profile"/>.</summary>
        public OffsetResult Save(HardwareProfile profile, OffsetTestSession session, AudioDeviceIdentity? device)
        {
            ArgumentNullException.ThrowIfNull(profile);
            ArgumentNullException.ThrowIfNull(session);
            ensureAvailable();

            var analysis = session.Analysis;
            var stats = analysis.Stats;
            var now = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            int stable = OffsetRecommendation.For(OsuClient.Stable, stats.MeanNanos);
            int lazer = OffsetRecommendation.For(OsuClient.Lazer, stats.MeanNanos);

            long id = database.Use(c =>
            {
                using var command = c.CreateCommand();
                command.CommandText = """
                    INSERT INTO offset_results (profile_id, created_at, mode, bpm, mean_ns, median_ns, sd_ns, unstable_rate, half_width_ns,
                                                taps_used, taps_counted, settled, recommended_stable, recommended_lazer,
                                                audio_device_id, audio_device_name)
                    VALUES ($profile, $at, $mode, $bpm, $mean, $median, $sd, $ur, $hw, $used, $counted, $settled, $stable, $lazer, $deviceId, $deviceName)
                    RETURNING id
                    """;
                command.Parameters.AddWithValue("$profile", profile.Id);
                command.Parameters.AddWithValue("$at", now.ToUnixTimeMilliseconds());
                command.Parameters.AddWithValue("$mode", session.Mode.ToString());
                command.Parameters.AddWithValue("$bpm", session.Bpm);
                command.Parameters.AddWithValue("$mean", stats.MeanNanos);
                command.Parameters.AddWithValue("$median", stats.MedianNanos);
                command.Parameters.AddWithValue("$sd", stats.StandardDeviationNanos);
                command.Parameters.AddWithValue("$ur", stats.UnstableRate);
                command.Parameters.AddWithValue("$hw", double.IsFinite(analysis.ConfidenceHalfWidthNanos) ? analysis.ConfidenceHalfWidthNanos : -1);
                command.Parameters.AddWithValue("$used", analysis.Used.Count);
                command.Parameters.AddWithValue("$counted", session.Counted);
                command.Parameters.AddWithValue("$settled", analysis.Settled ? 1 : 0);
                command.Parameters.AddWithValue("$stable", stable);
                command.Parameters.AddWithValue("$lazer", lazer);
                command.Parameters.AddWithValue("$deviceId", (object?)device?.Id ?? DBNull.Value);
                command.Parameters.AddWithValue("$deviceName", (object?)device?.Name ?? DBNull.Value);
                return (long)command.ExecuteScalar()!;
            });

            return new OffsetResult(id, profile.Id, now, session.Mode, session.Bpm, stats.MeanNanos, stats.MedianNanos, stats.StandardDeviationNanos,
                stats.UnstableRate, analysis.ConfidenceHalfWidthNanos, analysis.Used.Count, session.Counted, analysis.Settled, stable, lazer, device);
        }

        /// <summary>The most recent audio-mode result for a profile: the one its offset comes from.</summary>
        public OffsetResult? LatestAudioResult(HardwareProfile profile)
        {
            ArgumentNullException.ThrowIfNull(profile);
            var found = results("WHERE profile_id = $profile AND mode = 'Audio' ORDER BY created_at DESC, id DESC LIMIT 1", profile.Id);
            return found.Count > 0 ? found[0] : null;
        }

        /// <summary>Every result for a profile, oldest first (or for every profile, if null).</summary>
        public IReadOnlyList<OffsetResult> Results(HardwareProfile? profile = null) =>
            profile == null ? results("ORDER BY created_at, id", null) : results("WHERE profile_id = $profile ORDER BY created_at, id", profile.Id);

        private List<OffsetResult> results(string where, long? profileId)
        {
            if (!IsAvailable)
                return new List<OffsetResult>();

            return database.Use(c =>
            {
                using var command = c.CreateCommand();
                command.CommandText = "SELECT id, profile_id, created_at, mode, bpm, mean_ns, median_ns, sd_ns, unstable_rate, half_width_ns, "
                                      + "taps_used, taps_counted, settled, recommended_stable, recommended_lazer, audio_device_id, audio_device_name "
                                      + "FROM offset_results " + where;
                if (profileId is long id)
                    command.Parameters.AddWithValue("$profile", id);
                using var r = command.ExecuteReader();

                var list = new List<OffsetResult>();
                while (r.Read())
                {
                    if (!Enum.TryParse<OffsetTestMode>(r.GetString(3), out var mode))
                        continue; // from a newer Offbeat

                    var device = r.IsDBNull(16) ? null : new AudioDeviceIdentity(r.IsDBNull(15) ? null : r.GetString(15), r.GetString(16));
                    list.Add(new OffsetResult(r.GetInt64(0), r.GetInt64(1), DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(2)),
                        mode, r.GetDouble(4), r.GetDouble(5), r.GetDouble(6), r.GetDouble(7), r.GetDouble(8),
                        r.GetDouble(9) < 0 ? double.PositiveInfinity : r.GetDouble(9), r.GetInt32(10), r.GetInt32(11), r.GetInt32(12) != 0,
                        r.GetInt32(13), r.GetInt32(14), device));
                }

                return list;
            });
        }

        /// <summary>
        /// Whether the profile's offset should be re-tested because the audio output has changed since it was measured.
        /// </summary>
        public static bool NeedsRetest(OffsetResult? latest, AudioDeviceIdentity? current)
        {
            if (latest?.Device == null || current == null)
                return false;

            // Prefer the stable endpoint ID; fall back to the name when either side doesn't have one.
            return latest.Device.Id != null && current.Id != null
                ? !string.Equals(latest.Device.Id, current.Id, StringComparison.OrdinalIgnoreCase)
                : !string.Equals(latest.Device.Name, current.Name, StringComparison.Ordinal);
        }

        private void ensureAvailable()
        {
            if (!IsAvailable)
                throw new InvalidOperationException("Progress storage isn't available this session.");
        }
    }
}
