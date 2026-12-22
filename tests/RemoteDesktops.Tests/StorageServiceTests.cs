using System.IO;
using RemoteDesktops.Models;
using RemoteDesktops.Services;

namespace RemoteDesktops.Tests;

public sealed class StorageServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "RemoteDesktops.Tests", Guid.NewGuid().ToString("N"));

    private string DataFile => Path.Combine(_dir, "connections.json");
    private string BackupFile => DataFile + ".bak";

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void First_run_creates_sample_data()
    {
        var storage = new StorageService(_dir);

        var store = storage.Load();

        Assert.True(File.Exists(DataFile));
        Assert.NotEmpty(store.Connections);
        Assert.Null(storage.LoadWarning);
    }

    [Fact]
    public void Saved_data_loads_back_unchanged()
    {
        var storage = new StorageService(_dir);
        var folder = new FolderItem { Name = "Servers" };
        var store = new AppDataStore
        {
            Folders = { folder },
            Connections =
            {
                new ConnectionItem
                {
                    Name = "Box", Protocol = ProtocolType.Vnc, Host = "10.0.0.5", Port = 5901,
                    Username = "me", FolderId = folder.Id, SavePassword = true, EncryptedPassword = "abc"
                }
            },
            PreferredViewMode = ViewMode.Table
        };

        storage.Save(store);
        var loaded = new StorageService(_dir).Load();

        var conn = Assert.Single(loaded.Connections);
        Assert.Equal(("Box", ProtocolType.Vnc, "10.0.0.5", 5901, folder.Id, "abc"),
            (conn.Name, conn.Protocol, conn.Host, conn.Port, conn.FolderId, conn.EncryptedPassword));
        Assert.Equal(ViewMode.Table, loaded.PreferredViewMode);
    }

    [Fact]
    public void A_corrupt_file_is_kept_and_the_backup_is_restored()
    {
        var storage = new StorageService(_dir);
        storage.Save(new AppDataStore { Connections = { new ConnectionItem { Name = "Good" } } });
        storage.Save(new AppDataStore { Connections = { new ConnectionItem { Name = "Good" } } }); // creates .bak
        File.WriteAllText(DataFile, "{ this is not json");

        var loaded = storage.Load();

        Assert.Equal("Good", Assert.Single(loaded.Connections).Name);
        Assert.NotNull(storage.LoadWarning);
        Assert.Equal("{ this is not json", File.ReadAllText(DataFile)); // never overwritten on load
        Assert.Single(Directory.GetFiles(_dir, "connections.corrupt-*.json"));
    }

    [Fact]
    public void A_corrupt_file_without_backup_starts_empty_and_leaves_the_file_alone()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(DataFile, "garbage");
        File.Delete(BackupFile);

        var storage = new StorageService(_dir);
        var loaded = storage.Load();

        Assert.Empty(loaded.Connections);
        Assert.NotNull(storage.LoadWarning);
        Assert.Equal("garbage", File.ReadAllText(DataFile));
    }

    [Fact]
    public void Duplicate_ids_parent_cycles_and_invalid_values_are_repaired()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(DataFile, """
        {
          "Folders": [
            { "Id": "a", "Name": "A", "ParentId": "b" },
            { "Id": "b", "Name": "B", "ParentId": "a" },
            { "Id": "a", "Name": "Duplicate of A" }
          ],
          "Connections": [
            { "Id": "c", "Name": "One", "Protocol": 7, "Port": 0 },
            { "Id": "c", "Name": "Two", "Protocol": "Vnc", "Port": 99999 }
          ],
          "PreferredViewMode": 42
        }
        """);

        var loaded = new StorageService(_dir).Load();

        Assert.Equal(3, loaded.Folders.Select(f => f.Id).Distinct().Count());
        Assert.Equal(2, loaded.Connections.Select(c => c.Id).Distinct().Count());
        Assert.Contains(loaded.Folders, f => f.ParentId == null); // the a <-> b cycle is broken
        Assert.Equal(ViewMode.Thumbnail, loaded.PreferredViewMode);

        var one = loaded.Connections.Single(c => c.Name == "One");
        var two = loaded.Connections.Single(c => c.Name == "Two");
        Assert.Equal((ProtocolType.Rdp, 3389), (one.Protocol, one.Port));
        Assert.Equal((ProtocolType.Vnc, 5900), (two.Protocol, two.Port));
    }

    [Fact]
    public void Resource_sharing_flags_round_trip()
    {
        var storage = new StorageService(_dir);
        storage.Save(new AppDataStore
        {
            Connections =
            {
                new ConnectionItem
                {
                    Name = "Shared",
                    RedirectClipboard = false,
                    RedirectDrives = true,
                    RedirectPrinters = true,
                    RedirectAudio = false
                }
            }
        });

        var loaded = Assert.Single(new StorageService(_dir).Load().Connections);

        Assert.False(loaded.RedirectClipboard);
        Assert.True(loaded.RedirectDrives);
        Assert.True(loaded.RedirectPrinters);
        Assert.False(loaded.RedirectAudio);
    }

    [Fact]
    public void Legacy_connection_json_gets_default_resource_sharing_flags()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(DataFile, """
        {
          "Connections": [
            { "Id": "old1", "Name": "Legacy", "Protocol": "Rdp", "Host": "10.0.0.1", "Port": 3389 }
          ]
        }
        """);

        var loaded = Assert.Single(new StorageService(_dir).Load().Connections);

        Assert.True(loaded.RedirectClipboard);
        Assert.False(loaded.RedirectDrives);
        Assert.False(loaded.RedirectPrinters);
        Assert.True(loaded.RedirectAudio);
    }
}
