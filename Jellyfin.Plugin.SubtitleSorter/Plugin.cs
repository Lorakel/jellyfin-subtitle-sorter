namespace Jellyfin.Plugin.SubtitleSorter.Test;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.SubtitleSorter.Test.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

public sealed class RunReport
{
    public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? FinishedUtc { get; set; }
    public string State { get; set; } = "Running";
    public int Videos { get; set; }
    public int Changed { get; set; }
    public int Errors { get; set; }
    public int Skipped { get; set; }
    public int OmittedRows { get; set; }
    public List<SortResult> Results { get; set; } = new();
}

public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages, ILibraryPostScanTask
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private readonly ILibraryManager library;
    private readonly ILogger<Plugin> logger;
    private readonly SorterEngine engine = new();
    private RunReport? report;
    private int running;
    public static Plugin? Instance { get; private set; }
    public Plugin(IApplicationPaths paths, IXmlSerializer serializer, ILibraryManager library, ILogger<Plugin> logger) : base(paths, serializer)
    { this.library = library; this.logger = logger; Instance = this; }
    public override string Name => "Subtitle Sorter Test";
    public override Guid Id => Guid.Parse("84462878-9d26-4905-ad6c-a9e2dd25cb53");
    public override string Description => "Experimental subtitle tools for Jellyfin 12.4. Preview filters, copy or link subtitles, and inspect broken links.";
    public bool IsRunning => Volatile.Read(ref running) != 0;
    public RunReport? LastReport => Volatile.Read(ref report);
    public IEnumerable<PluginPageInfo> GetPages() => new[] { new PluginPageInfo { Name = "SubtitleSorterTest", EmbeddedResourcePath = GetType().Namespace + ".Configuration.configPage.html" } };
    public Task Run(IProgress<double> progress, CancellationToken token) => Configuration.RunAfterScan ? Execute(progress, token) : Task.CompletedTask;

    private static BaseItemKind Kind(FilterType type) => type switch { FilterType.Movie => BaseItemKind.Movie, FilterType.Episode => BaseItemKind.Episode, _ => BaseItemKind.Video };
    private List<BaseItem> Items(IEnumerable<Filter> filters) => filters.Where(f => f.Enabled && f.Type != FilterType.None).Select(f => Kind(f.Type)).Distinct().SelectMany(k => library.GetItemList(new InternalItemsQuery { IncludeItemTypes = new[] { k }, IsVirtualItem = false, Recursive = true }, false)).DistinctBy(i => i.Id).ToList();
    private static IEnumerable<Filter> FiltersFor(BaseItem item, PluginConfiguration config) => config.Filters.Where(f => Kind(f.Type).ToString() == item.GetBaseItemKind().ToString());

    public async Task Execute(IProgress<double> progress, CancellationToken token)
    {
        if (!await Gate.WaitAsync(0, token).ConfigureAwait(false)) throw new InvalidOperationException("Subtitle Sorter Test is already running.");
        Interlocked.Exchange(ref running, 1);
        var result = new RunReport();
        try
        {
            var config = Configuration;
            if (!config.Enabled) { result.State = "Disabled"; return; }
            var items = Items(config.Filters);
            foreach (var item in items)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var rows = engine.Plan(item.Path ?? string.Empty, FiltersFor(item, config), config, token);
                    bool changed = false;
                    foreach (var row in rows)
                    {
                        token.ThrowIfCancellationRequested();
                        changed |= engine.Apply(row, config.FileMode);
                        if (row.Status is "Linked" or "Copied") result.Changed++;
                        else if (row.Status == "Error") result.Errors++;
                        else result.Skipped++;
                        if (result.Results.Count < 500) result.Results.Add(row); else result.OmittedRows++;
                    }
                    if (changed) item.ChangedExternally();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    result.Errors++;
                    logger.LogError(ex, "Subtitle Sorter Test could not process {Path}", item.Path);
                    if (result.Results.Count < 500) result.Results.Add(new() { Source = item.Path ?? string.Empty, Status = "Error", Detail = ex.Message }); else result.OmittedRows++;
                }
                result.Videos++;
                progress.Report(100.0 * result.Videos / Math.Max(1, items.Count));
            }
            result.State = "Completed";
            progress.Report(100);
        }
        catch (OperationCanceledException) { result.State = "Cancelled"; throw; }
        catch { result.State = "Failed"; throw; }
        finally
        {
            result.FinishedUtc = DateTime.UtcNow;
            Volatile.Write(ref report, result);
            Interlocked.Exchange(ref running, 0);
            Gate.Release();
        }
    }

    public async Task<List<SortResult>> Inspect(string path, bool broken, bool repair, CancellationToken token)
    {
        if (!await Gate.WaitAsync(0, token).ConfigureAwait(false)) throw new InvalidOperationException("A sorter operation is already running.");
        try
        {
            var config = Configuration;
            var item = Items(config.Filters).FirstOrDefault(i => string.Equals(i.Path, path, StringComparison.Ordinal)) ?? throw new ArgumentException("No library item with an enabled matching media type was found at this path.");
            if (repair && !config.Enabled) throw new ArgumentException("Enable the test plugin before repairing links.");
            var rows = broken ? engine.BrokenLinks(path, FiltersFor(item, config), config, repair, token) : engine.Plan(path, FiltersFor(item, config), config, token);
            if (rows.Any(r => r.Status == "Repaired")) item.ChangedExternally();
            return rows;
        }
        finally { Gate.Release(); }
    }
}

public sealed class SorterTask : IScheduledTask
{
    public string Name => "Run Subtitle Sorter Test";
    public string Key => "SubtitleSorterTest";
    public string Description => "Apply saved Subtitle Sorter Test filters. Enable the plugin first. Stable plugin settings are separate.";
    public string Category => "Subtitle Sorter Test";
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => Array.Empty<TaskTriggerInfo>();
    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken) => (Plugin.Instance ?? throw new InvalidOperationException("Plugin not loaded.")).Execute(progress, cancellationToken);
}
