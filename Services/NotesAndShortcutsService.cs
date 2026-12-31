using System.IO;
using System.Text.Json;

namespace SearchFlow.Services;

public class QuickNote
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Text { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public class CustomShortcut
{
    public string Trigger { get; set; } = string.Empty;
    public string Target { get; set; } = string.Empty;
}

public class NotesService
{
    private readonly string _filePath;
    private readonly List<QuickNote> _notes = [];
    private readonly object _lock = new();

    public string FilePath => _filePath;

    public NotesService(string? customDir = null)
    {
        var dir = customDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SearchFlow");
        Directory.CreateDirectory(dir);
        _filePath = Path.Combine(dir, "notes.json");
        Load();
    }

    public List<QuickNote> GetAll()
    {
        lock (_lock)
            return _notes.Select(n => new QuickNote { Id = n.Id, Text = n.Text, CreatedUtc = n.CreatedUtc }).ToList();
    }

    public QuickNote Add(string text)
    {
        var note = new QuickNote { Text = text.Trim(), CreatedUtc = DateTime.UtcNow };
        lock (_lock)
        {
            _notes.Insert(0, note);
            SaveLocked();
        }
        return note;
    }

    public bool Delete(string id)
    {
        lock (_lock)
        {
            int removed = _notes.RemoveAll(n => string.Equals(n.Id, id, StringComparison.OrdinalIgnoreCase));
            if (removed > 0) SaveLocked();
            return removed > 0;
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_filePath)) return;
            var list = JsonSerializer.Deserialize<List<QuickNote>>(File.ReadAllText(_filePath));
            if (list != null)
            {
                lock (_lock)
                {
                    _notes.Clear();
                    _notes.AddRange(list);
                }
            }
        }
        catch { }
    }

    private void SaveLocked()
    {
        try
        {
            File.WriteAllText(_filePath, JsonSerializer.Serialize(_notes, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}

public class ShortcutsService
{
    private readonly string _filePath;
    private readonly List<CustomShortcut> _shortcuts = [];
    private readonly object _lock = new();

    public string FilePath => _filePath;

    public ShortcutsService(string? customDir = null)
    {
        var dir = customDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SearchFlow");
        Directory.CreateDirectory(dir);
        _filePath = Path.Combine(dir, "shortcuts.json");
        Load();
    }

    public List<CustomShortcut> GetAll()
    {
        lock (_lock)
            return _shortcuts.Select(s => new CustomShortcut { Trigger = s.Trigger, Target = s.Target }).ToList();
    }

    public void AddOrUpdate(string trigger, string target)
    {
        var t = trigger.Trim().ToLowerInvariant();
        var v = target.Trim();
        if (string.IsNullOrEmpty(t) || string.IsNullOrEmpty(v)) return;

        lock (_lock)
        {
            _shortcuts.RemoveAll(s => string.Equals(s.Trigger, t, StringComparison.OrdinalIgnoreCase));
            _shortcuts.Add(new CustomShortcut { Trigger = t, Target = v });
            SaveLocked();
        }
    }

    public bool Remove(string trigger)
    {
        lock (_lock)
        {
            int removed = _shortcuts.RemoveAll(s => string.Equals(s.Trigger, trigger.Trim(), StringComparison.OrdinalIgnoreCase));
            if (removed > 0) SaveLocked();
            return removed > 0;
        }
    }

    public void EnsureFileExists()
    {
        lock (_lock)
        {
            if (!File.Exists(_filePath))
                SaveLocked();
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_filePath)) return;
            var list = JsonSerializer.Deserialize<List<CustomShortcut>>(File.ReadAllText(_filePath));
            if (list != null)
            {
                lock (_lock)
                {
                    _shortcuts.Clear();
                    _shortcuts.AddRange(list);
                }
            }
        }
        catch { }
    }

    private void SaveLocked()
    {
        try
        {
            File.WriteAllText(_filePath, JsonSerializer.Serialize(_shortcuts, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}
