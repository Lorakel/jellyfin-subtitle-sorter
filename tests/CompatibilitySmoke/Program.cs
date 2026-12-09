using System.Reflection;
using System.Runtime.CompilerServices;
using Jellyfin.Plugin.SubtitleSorter.Test;
using Jellyfin.Plugin.SubtitleSorter.Test.Configuration;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;

int checks = 0;
void Check(bool condition, string name) { if (!condition) throw new Exception(name); checks++; Console.WriteLine("PASS: " + name); }
var root = Path.Combine(Path.GetTempPath(), "subtitle-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(Path.Combine(root, "Subs"));
string video = Path.Combine(root, "Example.RARBG.mp4");
File.WriteAllText(video, "video");
string Source(string name, string text) { string p=Path.Combine(root,"Subs",name);File.WriteAllText(p,text);return p; }
string Dest(string name) => Path.Combine(root,"Example.RARBG."+name);
var engine = new SorterEngine();
var filter = new Filter { Type=FilterType.Movie,LocationFilter="{Directory}/Subs",Identifier="rarbg" };
var config = new PluginConfiguration { FileMode="Copy" };
try
{
    Check(!config.Enabled && !config.RunAfterScan, "separate test defaults do not change files automatically");
    string english=Source("3_English.srt","English");
    Source("9_Swedish.SRT","Swedish");
    Source("mystery.srt","Unknown");
    Source("notes.txt","ignore");
    var plan=engine.Plan(video,new[]{filter},config,default);
    Check(plan.Count==3 && plan.All(r=>r.Status=="Ready"),"preview finds supported extensions including uppercase");
    Check(!File.Exists(Dest("3_English.srt")),"preview makes no changes");
    Check(plan.Any(r=>r.Destination==Dest("3_English.srt")),"original subtitle filename is preserved");
    Check(engine.Apply(plan.Single(r=>r.Source==english),"Copy"),"copy mode creates subtitle");
    Check(new FileInfo(Dest("3_English.srt")).LinkTarget==null,"copy is a real file");
    File.WriteAllText(english,"Changed source");
    Check(File.ReadAllText(Dest("3_English.srt"))=="English","copy is independent of source");
    plan=engine.Plan(video,new[]{filter},config,default);
    Check(plan.Single(r=>r.Source==english).Status=="Existing","existing files are preserved");
    config.Languages="en, sv";config.IncludeUnknownLanguages=false;
    plan=engine.Plan(video,new[]{filter},config,default);
    Check(plan.Single(r=>r.Source.EndsWith("mystery.srt")).Status=="LanguageSkipped","unknown language can be excluded");
    config.IncludeUnknownLanguages=true;
    Check(engine.Plan(video,new[]{filter},config,default).Single(r=>r.Source.EndsWith("mystery.srt")).Status=="Ready","unknown language can be included");
    Check(SorterEngine.DetectLanguage("3_English.srt")=="en" && SorterEngine.DetectLanguage("9_Swedish.srt")=="sv","numbered language filenames detected");
    Check(SorterEngine.DetectLanguage("English.Swedish.srt")==null,"ambiguous language is unknown");
    bool invalid=false;try { SorterEngine.SelectedLanguages("notalanguage"); }catch(ArgumentException){invalid=true;}Check(invalid,"invalid language selection is reported");
    config.Languages="";config.FileMode="Link";
    var row=engine.Plan(video,new[]{filter},config,default).Single(r=>r.Source.EndsWith("9_Swedish.SRT"));
    Check(engine.Apply(row,"Link") && new FileInfo(row.Destination).LinkTarget!=null,"link mode creates symlink");
    File.Delete(row.Source);
    Check(!SorterEngine.TargetExists(row.Destination) && new FileInfo(row.Destination).LinkTarget!=null,"test fixture has a broken link");
    Check(engine.BrokenLinks(video,new[]{filter},config,false,default).Single().Status=="Unresolved","missing source is not guessed");
    Source("9_Swedish.SRT","Swedish restored");
    // Break the link's target while keeping an exact-name source in the configured folder.
    File.Delete(row.Destination);File.CreateSymbolicLink(row.Destination,Path.Combine(root,"old","9_Swedish.SRT"));
    var broken=engine.BrokenLinks(video,new[]{filter},config,false,default);
    Check(broken.Single().Status=="Repairable" && !SorterEngine.TargetExists(row.Destination),"inspection proposes repair without changing link");
    var repaired=engine.BrokenLinks(video,new[]{filter},config,true,default);
    Check(repaired.Single().Status=="Repaired" && File.ReadAllText(row.Destination)=="Swedish restored","unique broken link repaired");
    Check(File.ReadAllText(Dest("3_English.srt"))=="English","repair preserves unrelated normal file");
    Check(!engine.BrokenLinks(video,new[]{filter},config,true,default).Any(),"working links are preserved");
    // Conflicting filters must never choose one language source arbitrarily.
    Directory.CreateDirectory(Path.Combine(root,"Other"));File.WriteAllText(Path.Combine(root,"Other","9_Swedish.SRT"),"Different");
    File.Delete(row.Destination);File.CreateSymbolicLink(row.Destination,Path.Combine(root,"missing.srt"));
    var other=new Filter {Type=FilterType.Movie,LocationFilter="{Directory}/Other"};
    Check(engine.Plan(video,new[]{filter,other},config,default).Single(r=>r.Destination==row.Destination).Status=="Conflict","conflicting destinations are reported");
    Check(engine.BrokenLinks(video,new[]{filter,other},config,true,default).Single().Status=="Unresolved" && !SorterEngine.TargetExists(row.Destination),"ambiguous link is not repaired");
    config.FileMode="Copy";
    Check(engine.BrokenLinks(video,new[]{filter},config,true,default).Single().Status=="Repaired" && new FileInfo(row.Destination).LinkTarget==null,"repair honors copy mode");
    filter.Enabled=false;
    Check(engine.Plan(video,new[]{filter},config,default).Single().Status=="NoFilter","disabled filters are respected");filter.Enabled=true;
    var cts=new CancellationTokenSource();cts.Cancel();bool cancelled=false;try{engine.Plan(video,new[]{filter},config,cts.Token);}catch(OperationCanceledException){cancelled=true;}Check(cancelled,"cancellation stops work");
    var auth=typeof(SorterController).GetCustomAttribute<AuthorizeAttribute>();Check(auth?.Policy==Policies.RequiresElevation,"inspection and report endpoints require administrator authorization");
    RuntimeHelpers.PrepareMethod(typeof(SorterTask).GetMethod(nameof(SorterTask.ExecuteAsync))!.MethodHandle);
    Check(!new SorterTask().GetDefaultTriggers().Any(),"manual task has no default automatic trigger");
    var paths = new Moq.Mock<MediaBrowser.Common.Configuration.IApplicationPaths>();
    paths.SetReturnsDefault<string>(root);
    paths.SetupGet(x => x.PluginConfigurationsPath).Returns(root);
    var library = new Moq.Mock<MediaBrowser.Controller.Library.ILibraryManager>();
    var movie = new MediaBrowser.Controller.Entities.Movies.Movie { Id = Guid.NewGuid(), Path = video };
    library.Setup(x => x.GetItemList(Moq.It.IsAny<MediaBrowser.Controller.Entities.InternalItemsQuery>(), false)).Returns(new List<MediaBrowser.Controller.Entities.BaseItem> { movie });
    var providers = new Moq.Mock<MediaBrowser.Controller.Providers.IProviderManager>();
    MediaBrowser.Controller.Entities.BaseItem.ProviderManager = providers.Object;
    MediaBrowser.Controller.Entities.BaseItem.FileSystem = new Moq.Mock<MediaBrowser.Model.IO.IFileSystem>().Object;
    var plugin = new Plugin(paths.Object, new Moq.Mock<MediaBrowser.Model.Serialization.IXmlSerializer>().Object, library.Object, Microsoft.Extensions.Logging.Abstractions.NullLogger<Plugin>.Instance);
    Check(plugin.Id != Guid.Parse("e1f630f5-6605-43be-96d8-d89a39c4d946"), "test plugin has a separate ID");
    Check(plugin.GetPages().Single().EmbeddedResourcePath == "Jellyfin.Plugin.SubtitleSorter.Test.Configuration.configPage.html", "test settings page uses isolated embedded resource");
    Check(typeof(Plugin).Assembly.GetManifestResourceNames().Contains(plugin.GetPages().Single().EmbeddedResourcePath), "settings page is embedded in the DLL");
    plugin.UpdateConfiguration(new PluginConfiguration());
    plugin.Configuration.Enabled = true;
    plugin.Configuration.Filters.Add(filter);
    plugin.Configuration.FileMode = "Copy";
    var preview = await plugin.Inspect(video,false,false,default);
    Check(preview.Count > 0, "preview resolves video through the Jellyfin library");
    await plugin.Execute(new Progress<double>(),default);
    Check(plugin.LastReport?.State == "Completed" && plugin.LastReport.Videos == 1 && !plugin.IsRunning, "manual run completes and reports library result");
    Check(plugin.LastReport!.Changed == 1, "manual run only creates the remaining subtitle");
    plugin.Configuration.Enabled = false;
    await plugin.Execute(new Progress<double>(),default);
    Check(plugin.LastReport?.State == "Disabled", "disabled plugin refuses manual file changes");
    bool denied = false;
    try { await plugin.Inspect(video,true,true,default); } catch(ArgumentException) { denied = true; }
    Check(denied, "disabled plugin refuses repairs");
    Console.WriteLine($"All {checks} checks passed.");
}
finally { Directory.Delete(root,true); }
