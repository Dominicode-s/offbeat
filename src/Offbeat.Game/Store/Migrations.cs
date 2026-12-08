namespace Offbeat.Game.Store
{
    /// <summary>
    /// Schema migrations, in order. Migration n takes the database from version n-1 to n.
    /// Never edit or reorder a migration that has shipped: add a new one.
    /// </summary>
    internal static class Migrations
    {
        public static readonly string[] ALL =
        {
            // 1: key/value settings (e.g. the audio device the last offset test ran on).
            """
            CREATE TABLE settings (
                key   TEXT PRIMARY KEY NOT NULL,
                value TEXT NOT NULL
            ) STRICT;
            """,

            // 2: hardware profiles (with the keys the player taps with) and offset test results.
            """
            CREATE TABLE hardware_profiles (
                id             INTEGER PRIMARY KEY,
                name           TEXT NOT NULL UNIQUE COLLATE NOCASE,
                created_at     INTEGER NOT NULL,
                preferred_keys TEXT NOT NULL DEFAULT ''
            ) STRICT;

            CREATE TABLE offset_results (
                id                   INTEGER PRIMARY KEY,
                profile_id           INTEGER NOT NULL REFERENCES hardware_profiles (id) ON DELETE CASCADE,
                created_at           INTEGER NOT NULL,
                mode                 TEXT NOT NULL,
                bpm                  REAL NOT NULL,
                mean_ns              REAL NOT NULL,
                median_ns            REAL NOT NULL,
                sd_ns                REAL NOT NULL,
                unstable_rate        REAL NOT NULL,
                half_width_ns        REAL NOT NULL,
                taps_used            INTEGER NOT NULL,
                taps_counted         INTEGER NOT NULL,
                settled              INTEGER NOT NULL,
                recommended_stable   INTEGER NOT NULL,
                recommended_lazer    INTEGER NOT NULL,
                audio_device_id      TEXT,
                audio_device_name    TEXT
            ) STRICT;

            CREATE INDEX offset_results_by_profile ON offset_results (profile_id, created_at);
            """,
        };
    }
}
