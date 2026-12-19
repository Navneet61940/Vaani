using Xunit;

// Many test classes call SqliteConnection.ClearAllPools(), which is process-wide and disposes connections
// that another test class is still using when classes run in parallel ("Cannot access a disposed object:
// SQLitePCL.sqlite3", observed intermittently). The whole suite takes ~5 s, so run it serially.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
