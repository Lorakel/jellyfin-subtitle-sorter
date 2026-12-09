namespace Jellyfin.Plugin.SubtitleSorter.Test;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Jellyfin.Plugin.SubtitleSorter.Test.Configuration;

public sealed class SortResult
{
    public string Source { get; set; } = string.Empty;
    public string Destination { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
}

public sealed class SorterEngine
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase) { ".srt", ".ass", ".ssa", ".sub", ".idx", ".vtt" };
    private static readonly Dictionary<string, string> LanguageAliases = BuildAliases();

    private static Dictionary<string, string> BuildAliases()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var culture in CultureInfo.GetCultures(CultureTypes.NeutralCultures).Where(c => c.TwoLetterISOLanguageName.Length == 2))
        {
            result[culture.TwoLetterISOLanguageName] = culture.TwoLetterISOLanguageName;
            result[culture.ThreeLetterISOLanguageName] = culture.TwoLetterISOLanguageName;
            result[culture.EnglishName] = culture.TwoLetterISOLanguageName;
            result[culture.NativeName] = culture.TwoLetterISOLanguageName;
        }
        result["swe"] = "sv";
        result["eng"] = "en";
        result["ger"] = "de";
        result["fre"] = "fr";
        result["dut"] = "nl";
        return result;
    }

    public static bool TargetExists(string path)
    {
        var info = new FileInfo(path);
        if (info.LinkTarget == null) return File.Exists(path) || Directory.Exists(path);
        try { return info.ResolveLinkTarget(true)?.Exists == true; }
        catch (IOException) { return false; }
    }

    public static string? DetectLanguage(string name)
    {
        var matches = Regex.Split(Path.GetFileNameWithoutExtension(name), @"[^\p{L}]+").Where(LanguageAliases.ContainsKey).Select(t => LanguageAliases[t]).Distinct().ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    public static string[] SelectedLanguages(string text)
    {
        var tokens = text.Split(new[] { ',', ';', ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return tokens.Select(t => LanguageAliases.TryGetValue(t, out var language) ? language : throw new ArgumentException("Unknown language: " + t)).Distinct().ToArray();
    }

    public static string Folder(string video, Filter filter) => Path.GetFullPath(filter.LocationFilter.Replace("{Directory}", Path.GetDirectoryName(video), StringComparison.Ordinal).Replace("{FileName}", Path.GetFileNameWithoutExtension(video), StringComparison.Ordinal));

    public List<SortResult> Plan(string video, IEnumerable<Filter> filters, PluginConfiguration config, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(video) || !TargetExists(video)) throw new ArgumentException("The video must be an existing absolute file path inside the Jellyfin container.");
        if (config.FileMode != "Link" && config.FileMode != "Copy") throw new ArgumentException("File mode must be Link or Copy.");
        var languages = SelectedLanguages(config.Languages);
        var results = new List<SortResult>();
        var destinations = new Dictionary<string, SortResult>(StringComparer.Ordinal);
        bool matched = false;
        foreach (var filter in filters.Where(f => f.Enabled && f.Type != FilterType.None))
        {
            token.ThrowIfCancellationRequested();
            if (!video.Contains(filter.Identifier ?? string.Empty, StringComparison.OrdinalIgnoreCase)) continue;
            matched = true;
            if (string.IsNullOrWhiteSpace(filter.LocationFilter))
            {
                results.Add(new() { Status = "Error", Detail = "Location filter is empty." });
                continue;
            }
            try
            {
                string folder = Folder(video, filter);
                if (!Directory.Exists(folder))
                {
                    results.Add(new() { Source = folder, Status = "MissingFolder", Detail = "Subtitle folder does not exist." });
                    continue;
                }
                bool found = false;
                foreach (string source in Directory.EnumerateFiles(folder).OrderBy(p => p, StringComparer.Ordinal))
                {
                    token.ThrowIfCancellationRequested();
                    if (!Extensions.Contains(Path.GetExtension(source))) continue;
                    found = true;
                    string destination = Path.Combine(Path.GetDirectoryName(video)!, Path.GetFileNameWithoutExtension(video) + "." + Path.GetFileName(source));
                    if (destinations.TryGetValue(destination, out var previous))
                    {
                        if (previous.Source != source)
                        {
                            previous.Status = "Conflict";
                            previous.Detail = "Several source files map to this destination. Nothing will be changed.";
                        }
                        continue;
                    }
                    var row = new SortResult { Source = source, Destination = destination, Status = "Ready", Detail = config.FileMode };
                    destinations[destination] = row;
                    results.Add(row);
                    string? language = DetectLanguage(source);
                    if (languages.Length > 0 && (language == null ? !config.IncludeUnknownLanguages : !languages.Contains(language)))
                    {
                        row.Status = "LanguageSkipped";
                        row.Detail = language ?? "Unknown language";
                    }
                    else if (!TargetExists(source)) { row.Status = "Error"; row.Detail = "Source is missing or is a broken link."; }
                    else if (new FileInfo(destination).LinkTarget != null && !TargetExists(destination)) { row.Status = "BrokenLink"; row.Detail = "Use Inspect broken links before repairing."; }
                    else if (File.Exists(destination) || Directory.Exists(destination)) { row.Status = "Existing"; row.Detail = "Existing destination is preserved."; }
                }
                if (!found) results.Add(new() { Source = folder, Status = "NoSubtitles", Detail = "No supported subtitle files in this folder (search is not recursive)." });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                results.Add(new() { Status = "Error", Detail = ex.Message });
            }
        }
        if (!matched) results.Add(new() { Status = "NoFilter", Detail = "No enabled filter matches this video." });
        return results;
    }

    public bool Apply(SortResult row, string mode)
    {
        if (row.Status != "Ready") return false;
        try
        {
            // Never replace an existing file or link, including broken links.
            if (File.Exists(row.Destination) || Directory.Exists(row.Destination) || new FileInfo(row.Destination).LinkTarget != null)
            { row.Status = "Existing"; row.Detail = "Destination appeared after preview; preserved."; return false; }
            if (mode == "Copy") { File.Copy(row.Source, row.Destination, false); row.Status = "Copied"; }
            else { File.CreateSymbolicLink(row.Destination, row.Source); row.Status = "Linked"; }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        { row.Status = "Error"; row.Detail = ex.Message; return false; }
    }

    public List<SortResult> BrokenLinks(string video, IEnumerable<Filter> filters, PluginConfiguration config, bool repair, CancellationToken token)
    {
        var plan = Plan(video, filters, config, token);
        var results = new List<SortResult>();
        string prefix = Path.GetFileNameWithoutExtension(video) + ".";
        foreach (var path in Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(video)!))
        {
            token.ThrowIfCancellationRequested();
            if (!Path.GetFileName(path).StartsWith(prefix, StringComparison.Ordinal) || !Extensions.Contains(Path.GetExtension(path))) continue;
            string? oldTarget = new FileInfo(path).LinkTarget;
            if (oldTarget == null || TargetExists(path)) continue;
            var candidate = plan.SingleOrDefault(r => r.Destination == path && r.Status == "BrokenLink");
            var row = new SortResult { Destination = path, Source = candidate?.Source ?? string.Empty, Status = candidate == null ? "Unresolved" : "Repairable", Detail = candidate == null ? "No unique source allowed by the saved filters. Link preserved." : "Old target: " + oldTarget };
            results.Add(row);
            if (!repair || candidate == null) continue;
            string temporary = path + ".sorter-test-" + Guid.NewGuid().ToString("N");
            try
            {
                if (!TargetExists(candidate.Source)) throw new IOException("Replacement source no longer exists.");
                if (config.FileMode == "Copy") File.Copy(candidate.Source, temporary, false);
                else File.CreateSymbolicLink(temporary, candidate.Source);
                if (new FileInfo(path).LinkTarget != oldTarget || TargetExists(path)) throw new IOException("Link changed since inspection; repair cancelled.");
                File.Move(temporary, path, true);
                row.Status = "Repaired";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            { row.Status = "Error"; row.Detail = ex.Message; }
            finally { if (File.Exists(temporary) || new FileInfo(temporary).LinkTarget != null) File.Delete(temporary); }
        }
        return results;
    }
}
