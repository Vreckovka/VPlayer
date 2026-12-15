using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Logger;
using PCloudClient;
using PCloudClient.Domain;
using VCore;
using PCloudFile = PCloudClient.Domain.FileInfo;

namespace VPlayer.AudioStorage.InfoDownloader.Clients.PCloud
{
  /// <summary>
  /// Uploads synchronized lyrics that exist only on this PC to pCloud. Files that pCloud already has are
  /// never overwritten, and nothing is uploaded unless pCloud's current contents could be listed.
  /// </summary>
  public class LocalLyricsUploader
  {
    private const int maxFailuresInRow = 3;
    private static readonly TimeSpan startDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan interval = TimeSpan.FromMinutes(30);

    private readonly IPCloudService cloudService;
    private readonly ILogger logger;

    /// <summary>Local files known to be in pCloud, so later passes only ask pCloud about new ones.</summary>
    private readonly HashSet<string> storedInCloud = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private int isStarted;

    public LocalLyricsUploader(IPCloudService cloudService, ILogger logger)
    {
      this.cloudService = cloudService ?? throw new ArgumentNullException(nameof(cloudService));
      this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    #region Start

    /// <summary>Checks in the background shortly after startup and then periodically until the application exits.</summary>
    public void Start(string localRoot)
    {
      if (Interlocked.Exchange(ref isStarted, 1) == 1)
        return;

      Task.Run(async () =>
      {
        await Task.Delay(startDelay);

        while (true)
        {
          try
          {
            await UploadMissingAsync(localRoot);
          }
          catch (Exception ex)
          {
            logger.Log(ex);
          }

          await Task.Delay(interval);
        }
      });
    }

    #endregion

    #region UploadMissingAsync

    /// <returns>Number of uploaded files.</returns>
    public async Task<int> UploadMissingAsync(string localRoot)
    {
      if (!Directory.Exists(localRoot) || !cloudService.IsUserLoggedIn())
        return 0;

      var candidates = Directory.EnumerateFiles(localRoot, "*.lrc", SearchOption.AllDirectories)
        .Where(x => !storedInCloud.Contains(x))
        .Select(x => new LocalLyrics(localRoot, x))
        .Where(x => x.Artist != null)
        .ToList();

      if (candidates.Count == 0)
        return 0;

      var cloudRoot = await cloudService.GetFolderInfo(PCloudLyricsProvider.lyricsFolderId, recursive: true);

      // A failed listing says nothing about what is missing.
      if (cloudRoot?.children == null)
        return 0;

      var folders = new Dictionary<string, long>();
      var files = new HashSet<string>();
      Index(cloudRoot, "", folders, files);

      int uploaded = 0, failed = 0, failedInRow = 0;

      foreach (var lyrics in candidates)
      {
        var artistKey = GetKey("", lyrics.Artist);
        var folderKey = lyrics.Album == null ? artistKey : GetKey(artistKey, lyrics.Album);
        var fileKey = GetKey(folderKey, lyrics.FileName);

        if (files.Contains(fileKey))
        {
          storedInCloud.Add(lyrics.Path);
          continue;
        }

        if (await UploadAsync(lyrics, artistKey, folderKey, folders))
        {
          files.Add(fileKey);
          storedInCloud.Add(lyrics.Path);
          uploaded++;
          failedInRow = 0;
        }
        else
        {
          failed++;

          // pCloud is refusing or unreachable; the next pass tries again.
          if (++failedInRow == maxFailuresInRow)
            break;
        }
      }

      if (uploaded > 0 || failed > 0)
        logger.Log(MessageType.Inform, $"Local lyrics missing in pCloud: uploaded {uploaded}, failed {failed}", true);

      return uploaded;
    }

    #endregion

    #region UploadAsync

    private async Task<bool> UploadAsync(LocalLyrics lyrics, string artistKey, string folderKey, Dictionary<string, long> folders)
    {
      try
      {
        // Lyrics are read back as UTF-8, whatever encoding the local file has.
        var content = await File.ReadAllTextAsync(lyrics.Path);

        if (string.IsNullOrWhiteSpace(content))
          return true;

        var folderId = await GetOrCreateFolderAsync(artistKey, lyrics.Artist, PCloudLyricsProvider.lyricsFolderId, folders);

        if (folderId != null && lyrics.Album != null)
          folderId = await GetOrCreateFolderAsync(folderKey, lyrics.Album, folderId.Value, folders);

        return folderId != null && await cloudService.CreateFileAndWrite(lyrics.FileName, Encoding.UTF8.GetBytes(content), folderId.Value);
      }
      catch (Exception ex)
      {
        logger.Log(ex);
        return false;
      }
    }

    private async Task<long?> GetOrCreateFolderAsync(string key, string name, long parentId, Dictionary<string, long> folders)
    {
      if (folders.TryGetValue(key, out var id))
        return id;

      var folder = await cloudService.CreateFolder(name, parentId);

      if (folder == null)
        return null;

      folders[key] = folder.id;
      return folder.id;
    }

    #endregion

    #region Index

    private static void Index(FolderInfo folder, string key, Dictionary<string, long> folders, HashSet<string> files)
    {
      foreach (var child in folder.children ?? Array.Empty<FileBase>())
      {
        var childKey = GetKey(key, child.name);

        if (child is FolderInfo childFolder)
        {
          if (!folders.ContainsKey(childKey))
            folders.Add(childKey, childFolder.id);

          Index(childFolder, childKey, folders, files);
        }
        else if (child is PCloudFile)
        {
          files.Add(childKey);
        }
      }
    }

    /// <summary>Names match the same way as when <see cref="PCloudProvider"/> looks lyrics up.</summary>
    private static string GetKey(string parentKey, string name)
    {
      var normalized = StringHelper.GetNormalizedName(name);

      return parentKey + "/" + (string.IsNullOrEmpty(normalized) ? name : normalized);
    }

    #endregion

    #region LocalLyrics

    private class LocalLyrics
    {
      public LocalLyrics(string root, string path)
      {
        Path = path;

        var parts = System.IO.Path.GetRelativePath(root, path).Split(System.IO.Path.DirectorySeparatorChar);
        FileName = parts.Last();

        // Artist\Album\file. Older versions split album names containing a slash into nested folders.
        if (parts.Length > 1)
          Artist = parts[0];
        if (parts.Length > 2)
          Album = string.Join("-", parts.Skip(1).Take(parts.Length - 2));
      }

      public string Path { get; }
      public string FileName { get; }
      public string Artist { get; }
      public string Album { get; }
    }

    #endregion
  }
}
