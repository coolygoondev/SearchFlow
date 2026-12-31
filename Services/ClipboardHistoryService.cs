using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Imaging;
using Clipboard = System.Windows.Clipboard;

namespace SearchFlow.Services;

public class ClipboardEntry
{
    public string EntryKind { get; set; } = "text"; // "text" | "image"
    public string Text { get; set; } = string.Empty;
    public string? ImagePath { get; set; }
    public int ImageWidth { get; set; }
    public int ImageHeight { get; set; }
    public string? ImageHash { get; set; }
    public DateTime CopiedUtc { get; set; } = DateTime.UtcNow;
}

public class ClipboardHistoryService
{
    private const int MaxEntries = 40;
    private const int MaxTextLength = 1500;

    private readonly string _filePath;
    private readonly string _imagesDir;
    private readonly List<ClipboardEntry> _entries = [];
    private readonly object _lock = new();
    private string? _lastSuppressedText;
    private string? _lastSuppressedImageHash;

    public ClipboardHistoryService(string? customDir = null)
    {
        var dir = customDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SearchFlow");
        Directory.CreateDirectory(dir);
        _filePath = Path.Combine(dir, "clipboard_history.json");
        _imagesDir = Path.Combine(dir, "clipboard_images");
        Load();
    }

    public void SuppressNext(string text) => _lastSuppressedText = text;
    public void SuppressNextImage(string? imageHash) => _lastSuppressedImageHash = imageHash;

    public void CaptureFromClipboard()
    {
        try
        {
            if (Clipboard.ContainsImage())
            {
                var img = Clipboard.GetImage();
                if (img != null && img.PixelWidth > 0 && img.PixelHeight > 0)
                {
                    using var ms = new MemoryStream();
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(img));
                    encoder.Save(ms);
                    var bytes = ms.ToArray();
                    if (bytes.Length > 0)
                    {
                        var hash = ComputeShortHash(bytes);
                        if (_lastSuppressedImageHash != null && string.Equals(hash, _lastSuppressedImageHash, StringComparison.OrdinalIgnoreCase))
                        {
                            _lastSuppressedImageHash = null;
                            return;
                        }
                        AddImageBytes(bytes, img.PixelWidth, img.PixelHeight, hash);
                        return;
                    }
                }
            }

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
            _entries.RemoveAll(e => e.EntryKind == "text" && string.Equals(e.Text, trimmed, StringComparison.Ordinal));
            _entries.Insert(0, new ClipboardEntry { EntryKind = "text", Text = trimmed, CopiedUtc = DateTime.UtcNow });
            EvictOverflowLocked();
            SaveLocked();
        }
    }

    public ClipboardEntry? AddImageBytes(byte[] pngBytes, int width, int height, string? hash = null)
    {
        if (pngBytes == null || pngBytes.Length == 0)
            return null;

        try
        {
            Directory.CreateDirectory(_imagesDir);
            var h = string.IsNullOrWhiteSpace(hash) ? ComputeShortHash(pngBytes) : hash.ToUpperInvariant();
            var filePath = Path.Combine(_imagesDir, $"{h}.png");

            if (!File.Exists(filePath))
                File.WriteAllBytes(filePath, pngBytes);

            var entry = new ClipboardEntry
            {
                EntryKind = "image",
                ImagePath = filePath,
                ImageWidth = width,
                ImageHeight = height,
                ImageHash = h,
                CopiedUtc = DateTime.UtcNow
            };

            lock (_lock)
            {
                _entries.RemoveAll(e => e.EntryKind == "image" && string.Equals(e.ImageHash, h, StringComparison.OrdinalIgnoreCase));
                _entries.Insert(0, entry);
                EvictOverflowLocked();
                SaveLocked();
            }
            return entry;
        }
        catch
        {
            return null;
        }
    }

    public bool RestoreImageToClipboard(string imagePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
                return false;

            var bytes = File.ReadAllBytes(imagePath);
            var hash = ComputeShortHash(bytes);

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(imagePath);
            bmp.EndInit();
            bmp.Freeze();

            SuppressNextImage(hash);
            Clipboard.SetImage(bmp);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static BitmapImage? LoadThumbnail(string? imagePath, int decodeWidth = 64)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            return null;

        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(imagePath);
            bmp.DecodePixelWidth = decodeWidth;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    public List<ClipboardEntry> GetEntries()
    {
        lock (_lock)
            return _entries.Select(e => new ClipboardEntry
            {
                EntryKind = e.EntryKind,
                Text = e.Text,
                ImagePath = e.ImagePath,
                ImageWidth = e.ImageWidth,
                ImageHeight = e.ImageHeight,
                ImageHash = e.ImageHash,
                CopiedUtc = e.CopiedUtc
            }).ToList();
    }

    public void Clear()
    {
        lock (_lock)
        {
            foreach (var e in _entries)
                TryDeleteImage(e.ImagePath);
            _entries.Clear();
            SaveLocked();
        }
    }

    private void EvictOverflowLocked()
    {
        while (_entries.Count > MaxEntries)
        {
            var last = _entries[^1];
            _entries.RemoveAt(_entries.Count - 1);
            if (last.EntryKind == "image" && !_entries.Any(e => string.Equals(e.ImagePath, last.ImagePath, StringComparison.OrdinalIgnoreCase)))
                TryDeleteImage(last.ImagePath);
        }
    }

    private static void TryDeleteImage(string? path)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                File.Delete(path);
        }
        catch { }
    }

    private static string ComputeShortHash(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data))[..16];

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
                    foreach (var item in list.Take(MaxEntries))
                    {
                        if (string.IsNullOrWhiteSpace(item.EntryKind))
                            item.EntryKind = "text";
                        if (item.EntryKind == "image" && (string.IsNullOrWhiteSpace(item.ImagePath) || !File.Exists(item.ImagePath)))
                            continue;
                        _entries.Add(item);
                    }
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
