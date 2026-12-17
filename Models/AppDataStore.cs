namespace RemoteDesktops.Models;

public class AppDataStore
{
    public List<FolderItem> Folders { get; set; } = new();
    public List<ConnectionItem> Connections { get; set; } = new();
    public ViewMode PreferredViewMode { get; set; } = ViewMode.Thumbnail;
}
