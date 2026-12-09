using System.Reflection;
using System.Runtime.CompilerServices;
using Jellyfin.Plugin.SubtitleSorter;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

// JIT the scan entry point against the actual 12.4 assemblies. This detects
// missing runtime types such as the old Jellyfin.Data.Enums.SortOrder.
RuntimeHelpers.PrepareMethod(typeof(Plugin).GetMethod(nameof(Plugin.Run))!.MethodHandle);
if (!typeof(ILibraryPostScanTask).IsAssignableFrom(typeof(Plugin)))
    throw new Exception("Plugin is not a library post-scan task.");

string root = Path.Combine(Path.GetTempPath(), "subtitle-sorter-test-" + Guid.NewGuid());
Directory.CreateDirectory(Path.Combine(root, "Subs"));
try
{
    var plugin = (Plugin)RuntimeHelpers.GetUninitializedObject(typeof(Plugin));
    var fs = new Mock<IFileSystem>();
    fs.Setup(x => x.DirectoryExists(It.IsAny<string>())).Returns((string p) => Directory.Exists(p));
    fs.Setup(x => x.FileExists(It.IsAny<string>())).Returns((string p) => File.Exists(p));
    fs.Setup(x => x.GetFiles(It.IsAny<string>(), It.IsAny<bool>())).Returns((string p, bool recursive) => Directory.GetFiles(p).Select(f => new FileSystemMetadata
    {
        FullName = f, Name = Path.GetFileName(f), Extension = Path.GetExtension(f)
    }));
    typeof(Plugin).GetField("_fileSystem", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(plugin, fs.Object);
    typeof(Plugin).GetField("_logger", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(plugin, NullLogger<Plugin>.Instance);
    fs.Setup(x => x.IsPathFile(It.IsAny<string>())).Returns(true);
    MediaBrowser.Controller.Entities.BaseItem.FileSystem = fs.Object;
    var mediaSources = new Mock<IMediaSourceManager>();
    mediaSources.Setup(x => x.GetPathProtocol(It.IsAny<string>())).Returns(MediaBrowser.Model.MediaInfo.MediaProtocol.File);
    MediaBrowser.Controller.Entities.BaseItem.MediaSourceManager = mediaSources.Object;
    var providers = new Mock<MediaBrowser.Controller.Providers.IProviderManager>();
    MediaBrowser.Controller.Entities.BaseItem.ProviderManager = providers.Object;
    var movie = new Movie { Path = Path.Combine(root, "Movie.mkv") };
    var filter = new Filter { Type = FilterType.Movie, LocationFilter = "{Directory}/Subs" };
    var runSorter = typeof(Plugin).GetMethod("RunSorter", BindingFlags.NonPublic | BindingFlags.Instance)!;
    File.WriteAllText(movie.Path, "test video placeholder");
    File.WriteAllText(Path.Combine(root, "Subs", "English.srt"), "English subtitles");
    File.WriteAllText(Path.Combine(root, "Subs", "Swedish.srt"), "Swedish subtitles");
    runSorter.Invoke(plugin, [movie, filter]);
    foreach (string language in new[] { "English", "Swedish" })
    {
        string destination = Path.Combine(root, "Movie." + language + ".srt");
        if (File.ReadAllText(destination) != language + " subtitles")
            throw new Exception("Subtitle content mismatch: " + language);
    }
    providers.Verify(x => x.QueueRefresh(It.IsAny<Guid>(),
        It.IsAny<MediaBrowser.Controller.Providers.MetadataRefreshOptions>(),
        It.IsAny<MediaBrowser.Controller.Providers.RefreshPriority>()), Times.Exactly(2));
    // Existing subtitles must not be overwritten on a subsequent scan.
    string existing = Path.Combine(root, "Movie.English.srt");
    File.Delete(existing);
    File.WriteAllText(existing, "Existing subtitle");
    runSorter.Invoke(plugin, [movie, filter]);
    if (File.ReadAllText(existing) != "Existing subtitle")
        throw new Exception("Existing subtitle was overwritten.");
    Console.WriteLine("PASS: Jellyfin 12.4 type loading, post-scan interface, two subtitle languages, and repeat scan without overwrite.");
}
finally
{
    Directory.Delete(root, true);
}
