using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using RemoteDesktops.Models;

namespace RemoteDesktops.Services;

public class StorageService
{
    private readonly string _dataFilePath;
    private readonly string _backupFilePath;
    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <param name="dataDirectory">Where to keep the data file; defaults to %LocalAppData%\RemoteDesktops.</param>
    public StorageService(string? dataDirectory = null)
    {
        string appDir = dataDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RemoteDesktops");
        Directory.CreateDirectory(appDir);
        _dataFilePath = Path.Combine(appDir, "connections.json");
        _backupFilePath = _dataFilePath + ".bak";
    }

    public string DataFilePath => _dataFilePath;

    /// <summary>
    /// Set when the data file could not be read normally. The UI shows it to the user.
    /// </summary>
    public string? LoadWarning { get; private set; }

    public AppDataStore Load()
    {
        LoadWarning = null;

        // First run: seed with sample data.
        if (!File.Exists(_dataFilePath))
        {
            var initial = CreateDefaultStore();
            try
            {
                Save(initial);
            }
            catch (Exception ex)
            {
                LoadWarning = $"Your connections file could not be created ({ex.Message}).\n\n" +
                              $"Changes may not be saved to:\n{_dataFilePath}";
            }
            return initial;
        }

        if (TryRead(_dataFilePath, out var store, out string? error))
            return store!;

        // The file exists but is unreadable. NEVER silently replace it with samples:
        // keep a copy of the damaged file, then try the last good backup.
        string preserved = PreserveCorruptFile();

        if (File.Exists(_backupFilePath) && TryRead(_backupFilePath, out var restored, out _))
        {
            LoadWarning =
                $"Your connections file could not be read ({error}).\n\n" +
                $"It was kept as:\n{preserved}\n\n" +
                "Your connections were restored from the last automatic backup.";
            return restored!;
        }

        LoadWarning =
            $"Your connections file could not be read ({error}).\n\n" +
            $"It was kept as:\n{preserved}\n\n" +
            "The app started with an empty list so nothing is overwritten.";
        return new AppDataStore();
    }

    /// <summary>
    /// Writes atomically (temp file + replace) and keeps the previous version as a .bak file.
    /// </summary>
    public void Save(AppDataStore store)
    {
        string json = JsonSerializer.Serialize(store, _jsonOptions);
        string tempPath = _dataFilePath + ".tmp";

        File.WriteAllText(tempPath, json);

        if (File.Exists(_dataFilePath))
            File.Replace(tempPath, _dataFilePath, _backupFilePath);
        else
            File.Move(tempPath, _dataFilePath);
    }

    private bool TryRead(string path, out AppDataStore? store, out string? error)
    {
        store = null;
        error = null;
        try
        {
            string json = File.ReadAllText(path);
            var parsed = JsonSerializer.Deserialize<AppDataStore>(json, _jsonOptions);
            if (parsed == null)
            {
                error = "the file is empty";
                return false;
            }

            Normalize(parsed);
            store = parsed;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private string PreserveCorruptFile()
    {
        string target = Path.Combine(
            Path.GetDirectoryName(_dataFilePath)!,
            $"connections.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        try
        {
            File.Copy(_dataFilePath, target, overwrite: false);
        }
        catch
        {
            // Best effort; the original file is still untouched on disk.
            target = _dataFilePath;
        }
        return target;
    }

    /// <summary>
    /// Repairs data that deserialized but would break the UI (nulls, duplicate ids, out-of-range values,
    /// parent cycles).
    /// </summary>
    private static void Normalize(AppDataStore store)
    {
        store.Folders ??= new List<FolderItem>();
        store.Connections ??= new List<ConnectionItem>();
        store.Folders.RemoveAll(f => f == null);
        store.Connections.RemoveAll(c => c == null);

        if (!Enum.IsDefined(store.PreferredViewMode))
            store.PreferredViewMode = ViewMode.Thumbnail;

        // Folder ids are used as dictionary keys, so duplicates would crash the folder tree.
        var folderIds = new HashSet<string>();
        foreach (var f in store.Folders)
        {
            if (string.IsNullOrWhiteSpace(f.Id) || !folderIds.Add(f.Id))
            {
                f.Id = Guid.NewGuid().ToString("N");
                folderIds.Add(f.Id);
            }
            f.Name ??= "Folder";
        }

        var connectionIds = new HashSet<string>();
        foreach (var c in store.Connections)
        {
            if (string.IsNullOrWhiteSpace(c.Id) || !connectionIds.Add(c.Id))
            {
                c.Id = Guid.NewGuid().ToString("N");
                connectionIds.Add(c.Id);
            }
            c.Name ??= string.Empty;
            c.Host ??= string.Empty;
            c.Username ??= string.Empty;
            c.Domain ??= string.Empty;
            c.Notes ??= string.Empty;
            c.GatewayHost ??= string.Empty;
            c.GatewayUsername ??= string.Empty;
            c.GatewayDomain ??= string.Empty;
            c.SshHost ??= string.Empty;
            c.SshUsername ??= string.Empty;
            c.SshPrivateKeyPath ??= string.Empty;
            if (!Enum.IsDefined(c.Protocol))
                c.Protocol = ProtocolType.Rdp;
            if (c.Port is <= 0 or > 65535)
                c.Port = c.Protocol == ProtocolType.Vnc ? 5900 : 3389;
            if (c.SshPort is <= 0 or > 65535)
                c.SshPort = 22;
        }

        // Break folder parent cycles / dangling parents so every folder stays reachable.
        var byId = new Dictionary<string, FolderItem>();
        foreach (var f in store.Folders)
            byId[f.Id] = f;

        foreach (var f in store.Folders)
        {
            var seen = new HashSet<string> { f.Id };
            string? parentId = f.ParentId;
            while (!string.IsNullOrEmpty(parentId))
            {
                if (!byId.TryGetValue(parentId, out var parent) || !seen.Add(parentId))
                {
                    f.ParentId = null;
                    break;
                }
                parentId = parent.ParentId;
            }
        }
    }

    private static AppDataStore CreateDefaultStore()
    {
        var workFolder = new FolderItem { Name = "Work Servers" };
        var labFolder = new FolderItem { Name = "Home Lab" };

        return new AppDataStore
        {
            Folders = new List<FolderItem> { workFolder, labFolder },
            Connections = new List<ConnectionItem>
            {
                new()
                {
                    Name = "Windows Server (Sample)",
                    Protocol = ProtocolType.Rdp,
                    Host = "192.168.1.10",
                    Port = 3389,
                    Username = "Administrator",
                    FolderId = workFolder.Id,
                    Notes = "Sample RDP connection — edit with your host details."
                },
                new()
                {
                    Name = "Linux Desktop (Sample)",
                    Protocol = ProtocolType.Vnc,
                    Host = "192.168.1.20",
                    Port = 5900,
                    FolderId = labFolder.Id,
                    Notes = "Sample VNC connection — edit with your host details."
                }
            },
            PreferredViewMode = ViewMode.Thumbnail
        };
    }
}
