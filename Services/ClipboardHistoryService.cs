using System.IO;
using System.Text.Json;
using Clipboard = System.Windows.Clipboard;

namespace SearchFlow.Services;

public class ClipboardEntry
{
    public string Text { get; set; } = string.Empty;
    public DateTime CopiedUtc { get; set; } = DateTime.UtcNow;
}

public class ClipboardHistoryService
{
    private const int MaxEntries = 40;
    private const int MaxTextLength = 1500;

    private readonly string _filePath;
    private readonly List<ClipboardEntry> _entries = [];
    private readonly object _lock = new();
    private string? _lastSuppressedText;

    public ClipboardHistoryService(string? customDir = null)
    {
        var dir = customDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SearchFlow");
        Directory.CreateDirectory(dir);
        _filePath = Path.Combine(dir, "clipboard_history.json");
        Load();
    }

    public void SuppressNext(string text) => _lastSuppressedText = text;

    public void CaptureFromClipboard()
    {
        try
        {
            if (!Clipboard.ContainsText())
                return;

            var text = Clipboard.GetText();
            if (string.IsNullOrWhiteSpace(text))
                return;

            if (_lastSuppressedText != null && string.Equals(text, _lastSuppressedText, StringComparison.Ordinal))
            {
                _lastSuppressedText = null;
                return;
            }

            AddText(text);
        }
        catch
        {
            // Clipboard may be temporarily locked by another process
        }
    }

    public void AddText(string text)
    {
        var trimmed = text.Trim();
        if (string.IsNullOrEmpty(trimmed)) return;
        if (trimmed.Length > MaxTextLength) trimmed = trimmed[..MaxTextLength];

        lock (_lock)
        {
            _entries.RemoveAll(e => string.Equals(e.Text, trimmed, StringComparison.Ordinal));
            _entries.Insert(0, new ClipboardEntry { Text = trimmed, CopiedUtc = DateTime.UtcNow });
            if (_entries.Count > MaxEntries)
                _entries.RemoveRange(MaxEntries, _entries.Count - MaxEntries);
            SaveLocked();
        }
    }

    public List<ClipboardEntry> GetEntries()
    {
        lock (_lock)
            return _entries.Select(e => new ClipboardEntry { Text = e.Text, CopiedUtc = e.CopiedUtc }).ToList();
    }

    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
            SaveLocked();
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_filePath)) return;
            var json = File.ReadAllText(_filePath);
            var list = JsonSerializer.Deserialize<List<ClipboardEntry>>(json);
            if (list != null)
            {
                lock (_lock)
                {
                    _entries.Clear();
                    _entries.AddRange(list.Take(MaxEntries));
                }
            }
        }
        catch { }
    }

    private void SaveLocked()
    {
        try
        {
            var json = JsonSerializer.Serialize(_entries, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_filePath, json);
        }
        catch { }
    }
}
