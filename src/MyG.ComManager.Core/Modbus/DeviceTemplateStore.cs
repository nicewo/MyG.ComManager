using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MyG.ComManager.Core.Modbus;

/// <summary>Cihaz şablonlarının klasördeki (*.json) dosya işlemleri. Arayüzden bağımsızdır.</summary>
public sealed class DeviceTemplateStore(string folder)
{
    public const string NewTemplateName = "Yeni şablon";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    public string Folder { get; } = folder;

    /// <summary>Klasördeki tüm şablonlar (ada göre). Okunamayan dosyalar atlanır, hata metni <paramref name="errors"/>'a eklenir.</summary>
    public List<DeviceTemplate> LoadAll(out List<string> errors)
    {
        errors = [];
        var list = new List<DeviceTemplate>();
        if (!Directory.Exists(Folder)) return list;
        foreach (var file in Directory.EnumerateFiles(Folder, "*.json").Order(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var t = Read(file);
                t.FilePath = file;
                list.Add(t);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                errors.Add($"{Path.GetFileName(file)}: {ex.Message}");
            }
        }
        return [.. list.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Şablonu kaydeder. Dosya yoksa adından benzersiz bir dosya adı seçilir (sonradan ad değişse de dosya adı sabit kalır).</summary>
    public void Save(DeviceTemplate t)
    {
        ArgumentNullException.ThrowIfNull(t);
        Directory.CreateDirectory(Folder);
        t.FilePath ??= UniqueFilePath(t.Name);
        Write(t, t.FilePath);
    }

    public void Delete(DeviceTemplate t)
    {
        ArgumentNullException.ThrowIfNull(t);
        if (t.FilePath is { } p && File.Exists(p)) File.Delete(p);
        t.FilePath = null;
    }

    /// <summary>Boş başlangıç şablonu (hazır register verilmez).</summary>
    public DeviceTemplate CreateEmpty(IEnumerable<string> existingNames)
    {
        var t = new DeviceTemplate { Name = UniqueName(NewTemplateName, existingNames) };
        Save(t);
        return t;
    }

    /// <summary>Şablonu kopyalar ("Ad (kopya)"), kaydeder ve döndürür.</summary>
    public DeviceTemplate Duplicate(DeviceTemplate source, IEnumerable<string> existingNames)
    {
        ArgumentNullException.ThrowIfNull(source);
        var copy = source.Clone();
        copy.FilePath = null;
        copy.Name = UniqueName(source.Name + " (kopya)", existingNames);
        Save(copy);
        return copy;
    }

    public void Export(DeviceTemplate t, string path)
    {
        ArgumentNullException.ThrowIfNull(t);
        Write(t, path);
    }

    /// <summary>JSON dosyasını şablon klasörüne alır; ad çakışırsa " (2)" eklenir. Geçersiz dosyada <see cref="InvalidDataException"/>/<see cref="JsonException"/> atar.</summary>
    public DeviceTemplate Import(string path, IEnumerable<string> existingNames)
    {
        var t = Read(path);
        t.FilePath = null;
        t.Name = UniqueName(t.Name, existingNames);
        Save(t);
        return t;
    }

    public static string UniqueName(string name, IEnumerable<string> existingNames)
    {
        var baseName = string.IsNullOrWhiteSpace(name) ? NewTemplateName : name.Trim();
        var set = new HashSet<string>(existingNames, StringComparer.CurrentCultureIgnoreCase);
        if (!set.Contains(baseName)) return baseName;
        for (var i = 2; ; i++)
        {
            var candidate = $"{baseName} ({i})";
            if (!set.Contains(candidate)) return candidate;
        }
    }

    /// <summary>Dosya adı için güvenli metin (geçersiz karakterler "_" olur).</summary>
    public static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder();
        foreach (var c in name.Trim()) sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        var s = sb.ToString().Trim('.', ' ');
        if (s.Length == 0) s = "sablon";
        return s.Length > 80 ? s[..80] : s;
    }

    private string UniqueFilePath(string name)
    {
        var stem = SafeFileName(name);
        var path = Path.Combine(Folder, stem + ".json");
        for (var i = 2; File.Exists(path); i++) path = Path.Combine(Folder, $"{stem} ({i}).json");
        return path;
    }

    private static DeviceTemplate Read(string path)
    {
        var json = File.ReadAllText(path, Encoding.UTF8);
        var t = JsonSerializer.Deserialize<DeviceTemplate>(json, Options) ?? throw new InvalidDataException("Dosya boş.");
        t.Rows ??= [];
        t.Rows.RemoveAll(r => r is null);
        foreach (var r in t.Rows)
        {
            r.Name ??= "";
            r.Address ??= "";
            r.Unit ??= "";
            if (!double.IsFinite(r.Multiplier)) r.Multiplier = 1;
        }
        t.Name = string.IsNullOrWhiteSpace(t.Name) ? Path.GetFileNameWithoutExtension(path) : t.Name.Trim();
        t.Note ??= "";
        return t;
    }

    private static void Write(DeviceTemplate t, string path)
    {
        var json = JsonSerializer.Serialize(t, Options);
        File.WriteAllText(path, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }
}
