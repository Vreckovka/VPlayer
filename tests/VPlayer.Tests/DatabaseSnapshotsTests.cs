using System;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using VPlayer.AudioStorage.AudioDatabase;
using Xunit;

namespace VPlayer.Tests
{
  public class DatabaseSnapshotsTests : IDisposable
  {
    private readonly string root = Path.Combine(Path.GetTempPath(), "VPlayer-Snapshots-" + Guid.NewGuid().ToString("N"));

    public DatabaseSnapshotsTests()
    {
      Directory.CreateDirectory(root);
    }

    public void Dispose()
    {
      if (Directory.Exists(root))
        Directory.Delete(root, true);
    }

    private string Database => Path.Combine(root, AudioDatabaseContext.DatabaseFileName);

    private string Snapshots => Path.Combine(root, DatabaseSnapshots.FolderName);

    private string Folder(string date) => Path.Combine(Snapshots, date);

    /// <summary>A library with one played and one unplayed song and video; the played song shows <paramref name="songTimePlayed"/>.</summary>
    private void WriteDatabase(string songTimePlayed = "00:10:00")
    {
      Execute(Database, $@"
DROP TABLE IF EXISTS FileInfos; DROP TABLE IF EXISTS SoundItems; DROP TABLE IF EXISTS VideoItems;
DROP TABLE IF EXISTS SoundItemPlaylists; DROP TABLE IF EXISTS VideoFilePlaylists;
CREATE TABLE FileInfos (Id INTEGER PRIMARY KEY, Name TEXT, Source TEXT, Extension TEXT);
CREATE TABLE SoundItems (Id INTEGER PRIMARY KEY, FileInfoEntityId INTEGER, Duration INTEGER, TimePlayed TEXT NOT NULL, IsFavorite INTEGER);
CREATE TABLE VideoItems (Id INTEGER PRIMARY KEY, FileInfoEntityId INTEGER, Duration INTEGER, TimePlayed TEXT NOT NULL, SubtitleTrack INTEGER);
CREATE TABLE SoundItemPlaylists (Id INTEGER PRIMARY KEY, Name TEXT, TotalPlayedTime TEXT, CoverPath TEXT);
CREATE TABLE VideoFilePlaylists (Id INTEGER PRIMARY KEY, Name TEXT, TotalPlayedTime TEXT, CoverPath TEXT);
INSERT INTO FileInfos VALUES (1, 'Played song', 'D:\Music\played.wav', '.wav'), (2, 'Unplayed song', 'D:\Music\unplayed.wav', '.wav'),
                             (3, 'Played video', 'D:\Video\played.mkv', '.mkv'), (4, 'Unplayed video', 'D:\Video\unplayed.mkv', '.mkv');
INSERT INTO SoundItems VALUES (10, 1, 120, '{songTimePlayed}', 1), (11, 2, 150, '00:00:00', 0);
INSERT INTO VideoItems VALUES (20, 3, 3600, '1.02:00:00', 0), (21, 4, 3600, '00:00:00', 0);
INSERT INTO SoundItemPlaylists VALUES (30, 'Albums', '2.03:04:05', 'cover.png');
INSERT INTO VideoFilePlaylists VALUES (40, 'Series', '04:00:00', 'cover.png');");
    }

    private static void Execute(string database, string sql)
    {
      using var connection = new SqliteConnection($"Data Source={database}");
      connection.Open();
      using var command = connection.CreateCommand();
      command.CommandText = sql;
      command.ExecuteNonQuery();
    }

    private static object[][] Query(string database, string sql)
    {
      using var connection = new SqliteConnection($"Data Source={database};Mode=ReadOnly");
      connection.Open();
      using var command = connection.CreateCommand();
      command.CommandText = sql;
      using var reader = command.ExecuteReader();
      var rows = new System.Collections.Generic.List<object[]>();
      while (reader.Read())
      {
        var row = new object[reader.FieldCount];
        reader.GetValues(row);
        rows.Add(row);
      }
      return rows.ToArray();
    }

    private static string SongTimePlayed(string database) =>
      (string)Query(database, "SELECT TimePlayed FROM SoundItems WHERE Id = 10")[0][0];

    [Fact]
    public void CreatesFullCopyAndPlayDataInDatedFolder()
    {
      WriteDatabase();

      var snapshot = DatabaseSnapshots.EnsureMonthlySnapshot(root, new DateTime(2026, 12, 12, 9, 0, 0));

      Assert.Equal(Folder("2026-12-12"), snapshot);
      Assert.Equal(File.ReadAllBytes(Database), File.ReadAllBytes(Path.Combine(snapshot, AudioDatabaseContext.DatabaseFileName)));
      Assert.Equal(new[] { DatabaseSnapshots.PlayDataFileName, AudioDatabaseContext.DatabaseFileName },
        Directory.GetFiles(snapshot).Select(Path.GetFileName).OrderBy(x => x).ToArray());
    }

    [Fact]
    public void PlayDataHoldsPlayedItemsWithFilePathsAndPlaylistTotals()
    {
      WriteDatabase();

      var playData = Path.Combine(DatabaseSnapshots.EnsureMonthlySnapshot(root, new DateTime(2026, 12, 12)), DatabaseSnapshots.PlayDataFileName);

      var songs = Query(playData, "SELECT s.Id, s.Duration, s.TimePlayed, f.Source FROM SoundItems s JOIN FileInfos f ON f.Id = s.FileInfoEntityId");
      Assert.Equal(new object[] { 10L, 120L, "00:10:00", @"D:\Music\played.wav" }, Assert.Single(songs));
      var videos = Query(playData, "SELECT v.Id, v.TimePlayed, f.Name FROM VideoItems v JOIN FileInfos f ON f.Id = v.FileInfoEntityId");
      Assert.Equal(new object[] { 20L, "1.02:00:00", "Played video" }, Assert.Single(videos));
      Assert.Equal(2L, Query(playData, "SELECT COUNT(*) FROM FileInfos")[0][0]);
      Assert.Equal(new object[] { 30L, "Albums", "2.03:04:05" }, Assert.Single(Query(playData, "SELECT * FROM SoundItemPlaylists")));
      Assert.Equal(new object[] { 40L, "Series", "04:00:00" }, Assert.Single(Query(playData, "SELECT * FROM VideoFilePlaylists")));
    }

    [Fact]
    public void PlayDataKeepsPlaysUnderOneSecond()
    {
      WriteDatabase("00:00:00.5000000");

      var playData = Path.Combine(DatabaseSnapshots.EnsureMonthlySnapshot(root, new DateTime(2026, 12, 12)), DatabaseSnapshots.PlayDataFileName);

      Assert.Equal("00:00:00.5000000", SongTimePlayed(playData));
    }

    [Fact]
    public void SkipsWhenThisMonthAlreadyHasSnapshot()
    {
      WriteDatabase("00:01:00");
      DatabaseSnapshots.EnsureMonthlySnapshot(root, new DateTime(2026, 12, 1));
      WriteDatabase("00:02:00");

      Assert.Null(DatabaseSnapshots.EnsureMonthlySnapshot(root, new DateTime(2026, 12, 28)));
      Assert.Single(Directory.GetDirectories(Snapshots));
      Assert.Equal("00:01:00", SongTimePlayed(Path.Combine(Folder("2026-12-01"), DatabaseSnapshots.PlayDataFileName)));
    }

    [Fact]
    public void CreatesNewSnapshotInNextMonth()
    {
      WriteDatabase("00:01:00");
      DatabaseSnapshots.EnsureMonthlySnapshot(root, new DateTime(2026, 12, 31));
      WriteDatabase("00:05:00");

      var snapshot = DatabaseSnapshots.EnsureMonthlySnapshot(root, new DateTime(2027, 1, 1));

      Assert.Equal(Folder("2027-01-01"), snapshot);
      Assert.Equal("00:05:00", SongTimePlayed(Path.Combine(snapshot, DatabaseSnapshots.PlayDataFileName)));
      Assert.Equal("00:01:00", SongTimePlayed(Path.Combine(Folder("2026-12-31"), DatabaseSnapshots.PlayDataFileName)));
    }

    [Fact]
    public void KeepsOnlyNewestThreeFullCopiesButAllPlayData()
    {
      WriteDatabase();
      foreach (var month in Enumerable.Range(1, 5))
        DatabaseSnapshots.EnsureMonthlySnapshot(root, new DateTime(2027, month, 3));

      string[] Having(string file) => Directory.GetDirectories(Snapshots)
        .Where(x => File.Exists(Path.Combine(x, file))).Select(Path.GetFileName).OrderBy(x => x).ToArray();

      Assert.Equal(new[] { "2027-03-03", "2027-04-03", "2027-05-03" }, Having(AudioDatabaseContext.DatabaseFileName));
      Assert.Equal(5, Having(DatabaseSnapshots.PlayDataFileName).Length);
    }

    [Fact]
    public void FinishesPlayDataFromThisMonthsCopyAfterAnInterruptedRun()
    {
      WriteDatabase("00:01:00");
      Directory.CreateDirectory(Folder("2026-12-05"));
      File.Copy(Database, Path.Combine(Folder("2026-12-05"), AudioDatabaseContext.DatabaseFileName));
      File.WriteAllText(Path.Combine(Folder("2026-12-05"), DatabaseSnapshots.PlayDataFileName + ".tmp"), "partial");
      WriteDatabase("00:09:00");

      var snapshot = DatabaseSnapshots.EnsureMonthlySnapshot(root, new DateTime(2026, 12, 12));

      Assert.Equal(Folder("2026-12-05"), snapshot);
      Assert.Equal("00:01:00", SongTimePlayed(Path.Combine(snapshot, DatabaseSnapshots.PlayDataFileName)));
      Assert.Equal(2, Directory.GetFiles(snapshot).Length);
    }

    [Fact]
    public void IgnoresUnrelatedFolders()
    {
      WriteDatabase();
      Directory.CreateDirectory(Path.Combine(Snapshots, "notes"));

      Assert.Equal(Folder("2026-12-12"), DatabaseSnapshots.EnsureMonthlySnapshot(root, new DateTime(2026, 12, 12)));
    }

    [Fact]
    public void CopiesWhileDatabaseIsOpenAndReleasesItsLock()
    {
      WriteDatabase();
      using var open = new SqliteConnection($"Data Source={Database}");
      open.Open();

      var snapshot = DatabaseSnapshots.EnsureMonthlySnapshot(root, new DateTime(2026, 12, 12));

      Assert.True(File.Exists(Path.Combine(snapshot, DatabaseSnapshots.PlayDataFileName)));
      using var write = open.CreateCommand();
      write.CommandText = "UPDATE SoundItems SET TimePlayed = '00:20:00' WHERE Id = 10";
      write.CommandTimeout = 1;
      Assert.Equal(1, write.ExecuteNonQuery());
    }

    [Fact]
    public void DoesNothingWithoutDatabase()
    {
      Assert.Null(DatabaseSnapshots.EnsureMonthlySnapshot(root, new DateTime(2026, 12, 12)));
      Assert.False(Directory.Exists(Snapshots));
    }
  }
}
