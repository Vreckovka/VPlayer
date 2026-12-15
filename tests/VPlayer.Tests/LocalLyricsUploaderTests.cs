using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Logger;
using Moq;
using PCloudClient;
using VPlayer.AudioStorage.InfoDownloader.Clients.PCloud;
using Xunit;

namespace VPlayer.Tests
{
  /// <summary>Runs the real pCloud client against a local server speaking pCloud's binary protocol.</summary>
  public class LocalLyricsUploaderTests : IDisposable
  {
    private const long LyricsFolder = 1302392188;
    private readonly string root = Path.Combine(Path.GetTempPath(), "VPlayerLyricsUpload-" + Guid.NewGuid());
    private readonly FakePCloud server = new FakePCloud();
    private readonly PCloudService service;
    private readonly LocalLyricsUploader uploader;

    public LocalLyricsUploaderTests()
    {
      Directory.CreateDirectory(root);
      var credentials = Path.Combine(root, "pcloud.txt");
      File.WriteAllText(credentials, JsonSerializer.Serialize(new LoginInfo {Email = "nobody@example.invalid", Password = "x", AuthToken = "token", DeviceId = "device"}));

      service = new PCloudService(credentials, new Mock<ILogger>().Object);
      SetField("host", "127.0.0.1");
      SetField("ssl", false);
      service.Initilize();
      uploader = new LocalLyricsUploader(service, new Mock<ILogger>().Object);
    }

    public void Dispose()
    {
      service.Dispose();
      server.Dispose();
      Directory.Delete(root, true);
    }

    private void SetField(string name, object value) =>
      typeof(PCloudService).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(service, value);

    private void AddLocal(string relativePath, string content)
    {
      var path = Path.Combine(root, relativePath);
      Directory.CreateDirectory(Path.GetDirectoryName(path));
      File.WriteAllText(path, content);
    }

    [Fact]
    public async Task UploadsOnlyMissingLyricsAndNeverOverwrites()
    {
      var artist = server.AddFolder(LyricsFolder, "Artist");
      var album = server.AddFolder(artist, "Album One");
      server.AddFile(album, "Artist - Kept.lrc", "cloud version");
      // Plain text does not count as synchronized lyrics.
      server.AddFile(album, "Artist - Missing.txt", "plain");
      AddLocal(@"Artist\Album one\Artist - Kept.lrc", "local version");
      AddLocal(@"Artist\Album one\Artist - Missing.lrc", "[00:01.00]Žltý");
      AddLocal(@"New Artist\New Album\New Artist - A.lrc", "[00:01.00]A");
      AddLocal(@"New Artist\New Album\New Artist - B.lrc", "[00:01.00]B");
      AddLocal(@"Loose\Loose - Song.lrc", "[00:01.00]C");

      Assert.Equal(4, await uploader.UploadMissingAsync(root));

      Assert.Equal("cloud version", server.Read("Artist/Album One/Artist - Kept.lrc"));
      Assert.Equal("[00:01.00]Žltý", server.Read("Artist/Album One/Artist - Missing.lrc"));
      Assert.Equal("[00:01.00]A", server.Read("New Artist/New Album/New Artist - A.lrc"));
      Assert.Equal("[00:01.00]B", server.Read("New Artist/New Album/New Artist - B.lrc"));
      Assert.Equal("[00:01.00]C", server.Read("Loose/Loose - Song.lrc"));
      Assert.Equal(1, server.Count("listfolder"));

      // Everything is known to be stored, so another pass does not even ask pCloud.
      Assert.Equal(0, await uploader.UploadMissingAsync(root));
      Assert.Equal(1, server.Count("listfolder"));
    }

    [Fact]
    public async Task UploadsNothingWhenTheCloudFolderCannotBeListed()
    {
      server.Refuse = "listfolder";
      AddLocal(@"Artist\Album\Artist - Song.lrc", "[00:01.00]A");
      Assert.Equal(0, await uploader.UploadMissingAsync(root));
      Assert.Equal(0, server.Count("uploadfile"));
      Assert.Equal(0, server.Count("createfolderifnotexists"));

      server.Refuse = null;
      Assert.Equal(1, await uploader.UploadMissingAsync(root));
    }

    [Fact]
    public async Task StopsAfterRepeatedRefusalsAndTriesAgainOnTheNextPass()
    {
      for (int i = 0; i < 10; i++) AddLocal($@"Artist\Album\Artist - Song {i}.lrc", "[00:01.00]A");
      server.Refuse = "uploadfile";
      Assert.Equal(0, await uploader.UploadMissingAsync(root));
      Assert.Equal(3, server.Count("uploadfile"));

      server.Refuse = null;
      Assert.Equal(10, await uploader.UploadMissingAsync(root));
    }

    [Theory]
    [InlineData("listfolder")]
    [InlineData("uploadfile")]
    public async Task ReconnectsWhenPCloudClosedTheIdleConnection(string command)
    {
      AddLocal(@"Artist\Album\Artist - Song.lrc", "[00:01.00]A");
      Assert.NotNull(await service.GetFoldersAsync(LyricsFolder));
      server.DropOnce = command;

      Assert.Equal(1, await uploader.UploadMissingAsync(root));
      Assert.Equal(2, server.Connections);
      Assert.Equal("[00:01.00]A", server.Read("Artist/Album/Artist - Song.lrc"));
    }

    [Fact]
    public async Task GivesUpAfterOneReconnect()
    {
      Assert.NotNull(await service.GetFoldersAsync(LyricsFolder));
      server.DropAlways = "listfolder";
      Assert.Null(await service.GetFoldersAsync(LyricsFolder));
      Assert.Equal(2, server.Connections);
    }

    private sealed class FakePCloud : IDisposable
    {
      private sealed class Node
      {
        public long Id, Parent;
        public string Name;
        public bool IsFolder;
        public byte[] Data;
      }

      private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 8398);
      private readonly List<Node> nodes = new List<Node> {new Node {Id = LyricsFolder, Name = "Lyrics", IsFolder = true}};
      private readonly List<string> commands = new List<string>();
      private long nextId = 1;
      public int Connections;
      public volatile string DropOnce, DropAlways, Refuse;

      public FakePCloud()
      {
        listener.Start();
        Task.Run(async () =>
        {
          try
          {
            while (true)
            {
              var client = await listener.AcceptTcpClientAsync();
              Connections++;
              _ = Task.Run(() => Serve(client));
            }
          }
          catch (Exception) { /* stopped */ }
        });
      }

      public void Dispose() => listener.Stop();
      public int Count(string command) { lock (nodes) return commands.Count(x => x == command); }
      public long AddFolder(long parent, string name) => Add(parent, name, null).Id;
      public void AddFile(long parent, string name, string text) => Add(parent, name, Encoding.UTF8.GetBytes(text));

      private Node Add(long parent, string name, byte[] data)
      {
        lock (nodes)
        {
          nodes.RemoveAll(x => data != null && x.Parent == parent && x.Name == name);
          var node = new Node {Id = nextId++, Parent = parent, Name = name, IsFolder = data == null, Data = data};
          nodes.Add(node);
          return node;
        }
      }

      public string Read(string path)
      {
        lock (nodes)
        {
          long id = LyricsFolder;
          Node node = null;
          foreach (var part in path.Split('/'))
          {
            node = nodes.Single(x => x.Parent == id && x.Name == part);
            id = node.Id;
          }
          return Encoding.UTF8.GetString(node.Data);
        }
      }

      private void Serve(TcpClient client)
      {
        try
        {
          using (client)
          using (var reader = new BinaryReader(client.GetStream()))
            while (true)
            {
              reader.ReadUInt16();
              var head = reader.ReadByte();
              long payload = (head & 0x80) != 0 ? reader.ReadInt64() : 0;
              var command = Encoding.ASCII.GetString(reader.ReadBytes(head & 0x7f));
              var args = new Dictionary<string, object>();
              for (int count = reader.ReadByte(); count > 0; count--)
              {
                var type = reader.ReadByte();
                var name = Encoding.ASCII.GetString(reader.ReadBytes(type & 0x3f));
                args[name] = (type >> 6) == 0 ? Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32()))
                  : (type >> 6) == 1 ? (object)reader.ReadInt64() : reader.ReadByte() != 0;
              }
              var data = reader.ReadBytes((int)payload);

              if (command == DropAlways) return;
              if (command == DropOnce) { DropOnce = null; return; }

              var body = new MemoryStream();
              Write(body, Answer(command, args, data));
              client.GetStream().Write(BitConverter.GetBytes((int)body.Length).Concat(body.ToArray()).ToArray());
            }
        }
        catch (Exception) { /* client went away */ }
      }

      private object Answer(string command, Dictionary<string, object> args, byte[] data)
      {
        lock (nodes)
        {
          commands.Add(command);
          if (command == Refuse) return new Dictionary<string, object> {["result"] = 2003L, ["error"] = "Access denied."};
          var answer = new Dictionary<string, object> {["result"] = 0L};
          switch (command)
          {
            case "userinfo": answer["userid"] = 1L; break;
            case "listfolder":
              answer["metadata"] = Describe(nodes.Single(x => x.Id == (long)args["folderid"]), true, (bool)args["recursive"]);
              break;
            case "createfolderifnotexists":
              var existing = nodes.SingleOrDefault(x => x.IsFolder && x.Parent == (long)args["folderid"] && x.Name == (string)args["name"]);
              answer["metadata"] = Describe(existing ?? Add((long)args["folderid"], (string)args["name"], null), false, false);
              break;
            case "uploadfile":
              answer["metadata"] = new object[] {Describe(Add((long)args["folderid"], (string)args["filename"], data), false, false)};
              break;
            default: answer["result"] = 2000L; break;
          }
          return answer;
        }
      }

      private Dictionary<string, object> Describe(Node node, bool contents, bool recursive)
      {
        var result = new Dictionary<string, object> {["isfolder"] = node.IsFolder, ["name"] = node.Name,
          ["parentfolderid"] = node.Parent, ["created"] = 1700000000L, ["modified"] = 1700000000L, ["icon"] = "folder"};
        result[node.IsFolder ? "folderid" : "fileid"] = node.Id;
        if (!node.IsFolder) { result["size"] = (long)node.Data.Length; result["contenttype"] = "text/plain"; result["hash"] = 1L; }
        if (node.IsFolder && contents)
          result["contents"] = nodes.Where(x => x.Parent == node.Id).Select(x => (object)Describe(x, recursive, recursive)).ToArray();
        return result;
      }

      private static void Write(Stream output, object value)
      {
        switch (value)
        {
          case bool flag: output.WriteByte((byte)(flag ? 19 : 18)); break;
          case long number: output.WriteByte(15); output.Write(BitConverter.GetBytes(number)); break;
          case string text:
            var bytes = Encoding.UTF8.GetBytes(text);
            output.WriteByte(3); output.Write(BitConverter.GetBytes(bytes.Length)); output.Write(bytes);
            break;
          case object[] items:
            output.WriteByte(17); foreach (var item in items) Write(output, item); output.WriteByte(255);
            break;
          case Dictionary<string, object> map:
            output.WriteByte(16);
            foreach (var pair in map) { Write(output, pair.Key); Write(output, pair.Value); }
            output.WriteByte(255);
            break;
        }
      }
    }
  }
}
