namespace Jellyfin.Plugin.SubtitleSorter.Test.Configuration;

using System.Collections.ObjectModel;
using MediaBrowser.Model.Plugins;

public class PluginConfiguration : BasePluginConfiguration
{
    public bool Enabled { get; set; } = false;
    public bool RunAfterScan { get; set; } = false;
    public string FileMode { get; set; } = "Link";
    public string Languages { get; set; } = string.Empty;
    public bool IncludeUnknownLanguages { get; set; } = true;
    public Collection<Filter> Filters { get; set; } = new();
}
