using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace VPlayer.AudioStorage.AudioDatabase
{
  /// <summary>
  /// Once per calendar month, on start, writes &lt;database directory&gt;\Snapshots\yyyy-MM-dd\ with:
  ///  - a plain copy of the whole database (backup; only the newest <see cref="FullCopiesToKeep"/> are kept),
  ///  - <see cref="PlayDataFileName"/>: played items, their file paths and playlist totals (kept forever),
  ///    so play time can be compared between any two months.
  /// </summary>
  public static class DatabaseSnapshots
  {
    public const string FolderName = "Snapshots";
    public const string PlayDataFileName = "PlayData.db";
    public const int FullCopiesToKeep = 3;
    private const string DateFormat = "yyyy-MM-dd";
    private const string TemporarySuffix = ".tmp";

    /// <summary>
    /// Creates whatever this month's snapshot is missing and removes old full copies.
    /// Returns this month's snapshot folder when something was created, otherwise null.
    /// </summary>
    public static string EnsureMonthlySnapshot(string databaseDirectory, DateTime now)
    {
      var database = Path.Combine(databaseDirectory, AudioDatabaseContext.DatabaseFileName);
      if (!File.Exists(database))
        return null;

      var root = Path.Combine(databaseDirectory, FolderName);
      var folder = GetSnapshotFolders(root).FirstOrDefault(x => x.Date.Year == now.Year && x.Date.Month == now.Month).Path
                   ?? Path.Combine(root, now.ToString(DateFormat, CultureInfo.InvariantCulture));

      var fullCopy = Path.Combine(folder, AudioDatabaseContext.DatabaseFileName);
      var playData = Path.Combine(folder, PlayDataFileName);
      var created = false;

      if (!File.Exists(playData))
      {
        Directory.CreateDirectory(folder);

        if (!File.Exists(fullCopy))
        {
          // Copy under a temporary name first, so an interrupted copy never counts as this month's snapshot.
          CopyWhileReadLocked(database, fullCopy + TemporarySuffix);
          File.Move(fullCopy + TemporarySuffix, fullCopy);
        }

        // Built from the copy, never from the live database.
        WritePlayData(fullCopy, playData);
        created = true;
      }

      RemoveOldFullCopies(root);

      return created ? folder : null;
    }

    /// <summary>
    /// Plain file copy taken while holding a SQLite read lock, so the running player cannot be
    /// in the middle of writing the file; its writes wait (busy timeout) until the copy is done.
    /// </summary>
    private static void CopyWhileReadLocked(string database, string target)
    {
      using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Mode = SqliteOpenMode.ReadOnly }.ToString()))
      {
        connection.Open();

        using (var command = connection.CreateCommand())
        {
          command.CommandText = "BEGIN; SELECT COUNT(*) FROM sqlite_master;";
          command.ExecuteScalar();

          try
          {
            File.Copy(database, target, true);
          }
          finally
          {
            command.CommandText = "COMMIT;";
            command.ExecuteNonQuery();
          }
        }
      }
    }

    private static void WritePlayData(string sourceDatabase, string playData)
    {
      var temporary = playData + TemporarySuffix;
      if (File.Exists(temporary))
        File.Delete(temporary);

      using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = temporary }.ToString()))
      {
        connection.Open();

        using (var attach = connection.CreateCommand())
        {
          attach.CommandText = "ATTACH DATABASE $source AS source";
          attach.Parameters.AddWithValue("$source", sourceDatabase);
          attach.ExecuteNonQuery();
        }

        using (var command = connection.CreateCommand())
        {
          command.CommandText = @"
BEGIN;
CREATE TABLE SoundItems AS
  SELECT Id, FileInfoEntityId, Duration, TimePlayed FROM source.SoundItems WHERE TimePlayed <> '00:00:00';
CREATE TABLE VideoItems AS
  SELECT Id, FileInfoEntityId, Duration, TimePlayed FROM source.VideoItems WHERE TimePlayed <> '00:00:00';
CREATE TABLE FileInfos AS
  SELECT Id, Name, Source FROM source.FileInfos
  WHERE Id IN (SELECT FileInfoEntityId FROM SoundItems UNION SELECT FileInfoEntityId FROM VideoItems);
CREATE TABLE SoundItemPlaylists AS SELECT Id, Name, TotalPlayedTime FROM source.SoundItemPlaylists;
CREATE TABLE VideoFilePlaylists AS SELECT Id, Name, TotalPlayedTime FROM source.VideoFilePlaylists;
COMMIT;
DETACH DATABASE source;";
          command.ExecuteNonQuery();
        }
      }

      File.Move(temporary, playData);
    }

    private static void RemoveOldFullCopies(string root)
    {
      var withFullCopy = GetSnapshotFolders(root)
        .Where(x => File.Exists(Path.Combine(x.Path, AudioDatabaseContext.DatabaseFileName)))
        .OrderByDescending(x => x.Date)
        .Skip(FullCopiesToKeep);

      foreach (var (path, _) in withFullCopy)
      {
        // Only after this folder's play data exists, so a month is never left without either.
        if (File.Exists(Path.Combine(path, PlayDataFileName)))
          File.Delete(Path.Combine(path, AudioDatabaseContext.DatabaseFileName));
      }
    }

    private static IEnumerable<(string Path, DateTime Date)> GetSnapshotFolders(string root)
    {
      if (!Directory.Exists(root))
        yield break;

      foreach (var path in Directory.EnumerateDirectories(root))
      {
        if (DateTime.TryParseExact(Path.GetFileName(path), DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
          yield return (path, date);
      }
    }
  }
}
