using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace RemoteDesktops.Models;

public class FolderItem : INotifyPropertyChanged
{
    private string _name = "New Folder";
    private string? _parentId;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name
    {
        get => _name;
        set
        {
            if (_name != value)
            {
                _name = value;
                OnPropertyChanged();
            }
        }
    }

    public string? ParentId
    {
        get => _parentId;
        set
        {
            if (_parentId != value)
            {
                _parentId = value;
                OnPropertyChanged();
            }
        }
    }

    [JsonIgnore]
    public ObservableCollection<FolderItem> Children { get; } = new();

    [JsonIgnore]
    public bool IsSystemNode { get; set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
