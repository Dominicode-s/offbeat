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

            // 3: every drill run: its spec, the numbers for lists and personal bests, and the raw tap log to re-score it from.
            """
            CREATE TABLE drill_runs (
                id               INTEGER PRIMARY KEY,
                profile_id       INTEGER REFERENCES hardware_profiles (id) ON DELETE SET NULL,
                created_at       INTEGER NOT NULL,
                drill_key        TEXT NOT NULL,
                spec             TEXT NOT NULL,
                od               REAL NOT NULL,
                completed        INTEGER NOT NULL,
                accuracy         REAL NOT NULL,
                unstable_rate    REAL NOT NULL,
                mean_error_ms    REAL NOT NULL,
                max_combo        INTEGER NOT NULL,
                great            INTEGER NOT NULL,
                ok               INTEGER NOT NULL,
                meh              INTEGER NOT NULL,
                miss             INTEGER NOT NULL,
                taps             INTEGER NOT NULL,
                taps_per_second  REAL NOT NULL,
                top_bpm          REAL NOT NULL,
                wrong_keys       INTEGER NOT NULL,
                stray_taps       INTEGER NOT NULL,
                top_set_ur       REAL NOT NULL,
                keyed_accuracy   REAL NOT NULL,
                client_version   TEXT NOT NULL,
                log              BLOB NOT NULL
            ) STRICT;

            CREATE INDEX drill_runs_by_drill ON drill_runs (drill_key, od, created_at);
            CREATE INDEX drill_runs_by_time ON drill_runs (created_at);
            """,

            // 4: saved drill settings, and the offset each run was played with.
            """
            CREATE TABLE drill_presets (
                id         INTEGER PRIMARY KEY,
                name       TEXT NOT NULL UNIQUE COLLATE NOCASE,
                spec       TEXT NOT NULL,
                created_at INTEGER NOT NULL
            ) STRICT;

            ALTER TABLE drill_runs ADD COLUMN offset_ns INTEGER NOT NULL DEFAULT 0;
            """,

            // 5: leaderboard submissions: which ranked drill a run was, and how sending it went.
            """
            ALTER TABLE drill_runs ADD COLUMN ranked_drill_id INTEGER;
            ALTER TABLE drill_runs ADD COLUMN ranked_server TEXT;
            ALTER TABLE drill_runs ADD COLUMN submission TEXT;
            """,

            // 6: training plans (your own; the starter plans are built in) and the sessions done of each.
            """
            CREATE TABLE plans (
                id         INTEGER PRIMARY KEY,
                name       TEXT NOT NULL UNIQUE COLLATE NOCASE,
                plan       TEXT NOT NULL,
                created_at INTEGER NOT NULL
            ) STRICT;

            CREATE TABLE plan_sessions (
                id            INTEGER PRIMARY KEY,
                plan_key      TEXT NOT NULL,
                session_index INTEGER NOT NULL,
                completed_at  INTEGER NOT NULL,
                targets_met   INTEGER NOT NULL,
                targets       INTEGER NOT NULL
            ) STRICT;

            CREATE INDEX plan_sessions_by_plan ON plan_sessions (plan_key, completed_at);
            """,

            // 7: plans finished, recorded as they're finished (working it out later from keys that move on restart and
            // delete, and plans that get edited, isn't reliable).
            """
            CREATE TABLE plans_finished (
                id          INTEGER PRIMARY KEY,
                plan_name   TEXT NOT NULL,
                finished_at INTEGER NOT NULL
            ) STRICT;
            """,
        };
    }
}
