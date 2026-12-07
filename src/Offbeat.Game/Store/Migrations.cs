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
        };
    }
}
