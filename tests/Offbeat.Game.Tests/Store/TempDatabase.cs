using System;
using System.IO;
using Microsoft.Data.Sqlite;
using Offbeat.Core.Scoring;
using Offbeat.Game.Store;

namespace Offbeat.Game.Tests.Store
{
    /// <summary>A database in its own temporary folder, deleted on dispose.</summary>
    public sealed class TempDatabase : IDisposable
    {
        private readonly string directory;
        private bool disposed;

        public LocalDatabase Database { get; }

        public string Path { get; }

        public TempDatabase(Func<string, LocalDatabase>? open = null)
        {
            directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "offbeat-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            Path = System.IO.Path.Combine(directory, LocalDatabase.FILE_NAME);
            Database = (open ?? LocalDatabase.Open)(Path);
        }

        public void Dispose()
        {
            if (disposed)
                return;

            disposed = true;
            Database.Dispose();
            SqliteConnection.ClearAllPools();

            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                // A test host still holding the file: the temp folder gets cleaned up eventually anyway.
            }
        }

        /// <summary>A finished test where every tap was <paramref name="meanMs"/> late, give or take a millisecond.</summary>
        public static OffsetTestSession Finished(OffsetTestMode mode, double meanMs, double bpm = 120)
        {
            var session = new OffsetTestSession(mode, bpm);
            long interval = (long)(60e9 / bpm);

            for (int beat = 0; !session.IsComplete; beat++)
            {
                long beatTime = 2_000_000_000L + beat * interval;
                session.Add(beatTime + (long)(meanMs * 1e6) + (beat % 3 - 1) * 1_000_000, beat, beatTime);
            }

            return session;
        }
    }
}
