using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SkinSwitchNative;

internal static class Locale {
    static Stream OpenEnglish() => typeof(Locale).Assembly.GetManifestResourceStream("en.json")
        ?? throw new InvalidOperationException("Missing en.json");
    static readonly Dictionary<string,string> english = ReadEnglish();
    static IReadOnlyDictionary<string,string> current = english;
    static readonly Regex fields = new(@"\{\d+(?::[^{}]+)?\}", RegexOptions.CultureInvariant);
    static readonly Regex formatTokens = new(@"\G(?:[^{}]+|\{\{|\}\}|(?<field>\{\d+(?::[^{}]+)?\}))", RegexOptions.CultureInvariant);

    static Dictionary<string,string> ReadEnglish() {
        using var file = OpenEnglish();
        return JsonSerializer.Deserialize<Dictionary<string,string>>(file);
    }
    internal static IReadOnlyDictionary<string,string> English => english;
    internal static IReadOnlyDictionary<string,string> Active => current;
    internal static string Text(string key, params object[] values) {
        string line = current.TryGetValue(key, out var translated) ? translated : english[key];
        string result = values.Length == 0 ? line : string.Format(CultureInfo.CurrentCulture, line, values);
        return ReportMessage.Remember(result,key,values);
    }
    internal static string FileFilter(string key,string pattern) => Text(key).Replace('|','｜')+"|"+pattern;
    static string Preference(string folder) => Path.Combine(folder, "translation.json");
    static HashSet<string> Placeholders(string line) {
        var tokens=formatTokens.Matches(line);
        if(tokens.Sum(token=>token.Length)!=line.Length)throw new FormatException();
        return tokens.Where(token=>token.Groups["field"].Success).Select(token=>token.Value).ToHashSet(StringComparer.Ordinal);
    }
    static Dictionary<string,string> Parse(byte[] bytes) {
        try { return ParseObject(bytes); }
        catch (InvalidOperationException error) { throw new InvalidDataException(Text("language.object"),error); }
    }
    static Dictionary<string,string> ParseObject(byte[] bytes) {
        using var stream = new MemoryStream(bytes);
        using var doc = JsonDocument.Parse(stream);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException(Text("language.object"));
        var result = new Dictionary<string,string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in doc.RootElement.EnumerateObject()) {
            if (!seen.Add(item.Name) || item.Value.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(item.Value.GetString()))
                throw new InvalidDataException(Text("language.entry", item.Name));
            if (!english.TryGetValue(item.Name, out var source)) continue;
            string value = item.Value.GetString();
            if (fields.IsMatch(source) || fields.IsMatch(value)) {
                try {
                    var format = CompositeFormat.Parse(value);
                    if (format.MinimumArgumentCount != CompositeFormat.Parse(source).MinimumArgumentCount ||
                        !Placeholders(source).SetEquals(Placeholders(value)))
                        throw new FormatException();
                } catch (FormatException) { throw new InvalidDataException(Text("language.fields", item.Name)); }
            }
            result.Add(item.Name, value);
        }
        if (result.Count == 0) throw new InvalidDataException(Text("language.empty"));
        return result;
    }
    internal static void LoadFile(string path) => current = Parse(File.ReadAllBytes(path));
    internal static void LoadSaved(string folder) {
        current = english;
        try {
            if (File.Exists(Preference(folder))) LoadFile(Preference(folder));
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { }
    }
    internal static void Install(string path, string folder) {
        byte[] bytes = File.ReadAllBytes(path);
        var parsed = Parse(bytes);
        Directory.CreateDirectory(folder);
        string stage = Path.Combine(folder, ".translation-" + Guid.NewGuid().ToString("N") + ".tmp");
        try {
            File.WriteAllBytes(stage, bytes);
            File.Move(stage, Preference(folder), true);
        } finally { File.Delete(stage); }
        current = parsed;
    }
    internal static void UseEnglish(string folder) {
        if (File.Exists(Preference(folder))) File.Delete(Preference(folder));
        current = english;
    }
    internal static void SaveEnglish(string path) {
        using var template = OpenEnglish();
        using var destination = File.Create(path);
        template.CopyTo(destination);
    }
}
