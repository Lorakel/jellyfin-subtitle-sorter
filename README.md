# Subtitle Sorter Test

An experimental, separately installable edition of [BennyStarfighter's Subtitle Sorter](https://github.com/bennystarfighter/jellyfin-subtitle-sorter), maintained in the Lorakel fork. Licensed under GPL-3.0; see [LICENSE](LICENSE).

**Test release: 2.0.0.1. Built against Jellyfin 12.4.0 and .NET 10.** This release has automated checks and a settings-page test using a mock API. It still needs validation on a real Jellyfin server. Confirmation that the stable edition works on Ubuntu/Docker does not establish that this test release works there.

This branch has its own plugin name, assembly, ID, configuration and catalog. It does not update the stable Subtitle Sorter installation. File changes and automatic runs are disabled by default, and no filters are enabled until you add them.

## Install through Jellyfin

1. Open **Dashboard → Plugins → Repositories** and add a repository called **Subtitle Sorter Test** using this URL:

   ```text
   https://raw.githubusercontent.com/Lorakel/jellyfin-subtitle-sorter/codex/subtitle-sorter-test/manifest.json
   ```

2. Open the catalog, install **Subtitle Sorter Test**, and restart Jellyfin.
3. Open its settings. Add a filter template, adjust the identifier and location, then save.
4. Enter the full path of a library video **as seen inside the Jellyfin container**. Click **Test filters**. This changes no files.
5. Before enabling file changes, disable the stable sorter for the same media. The plugins have separate settings but access the same media folders.
6. Choose **Symbolic links** or **Copy subtitle files**, enable file changes, save, and click **Run now**. Review the report. Automatic runs after library scans are optional and remain off until selected.

To stop testing, disable/uninstall Subtitle Sorter Test and restart Jellyfin. Re-enable the stable plugin if desired. Uninstalling does not remove subtitles already created; there is no undo operation.

## Features

- **Test filters:** preview sources, destinations and reasons for skipped files for one library video.
- **Run now / Cancel run:** a manual task under the plugin settings and Dashboard → Scheduled Tasks. Cancellation stops further work; it does not undo completed changes.
- **Reports:** totals and up to 500 detail rows from the last full run, kept in memory until restart.
- **Link or copy:** explicit choice. Link errors are reported without silently switching to copies. Existing files and working links are preserved.
- **Language filtering:** leave blank for all languages, or enter codes such as `en, sv`. Detection uses filename tokens such as `English`, `Swedish`, `en` or `swe`; it does not read subtitle contents. Unknown/ambiguous languages can be included. Original subtitle filenames are preserved.
- **Filter templates:** movies in `Subs`, episodes in `Subs/{FileName}`, movies in `Subtitles`, or a custom filter.
- **Broken-link inspection and repair:** inspect one video first. Repair only replaces broken subtitle links with one exact source filename match allowed by the saved filters. Missing or conflicting sources remain untouched. Replacements follow the link/copy setting.

## Filters and limitations

The identifier matches the full video path, ignoring case. Leave it empty to include all videos of the selected media type. `{Directory}` expands to the video's folder; `{FileName}` expands to its basename without extension. Only files directly inside the resulting folder are searched; search is not recursive.

Supported extensions are `.srt`, `.ass`, `.ssa`, `.sub`, `.idx` and `.vtt`, ignoring case. A subtitle is placed beside the video as `<video basename>.<original subtitle filename>`. Filters must identify the correct source folder: the plugin does not infer episode matching inside a shared folder. It does not download subtitles or rename language labels.

The Jellyfin process needs read access to sources and write access to destination folders. Symbolic links require source paths to remain accessible inside the container. Copies remain independent of their source. Repair is explicit; normal runs leave broken destination links for inspection.

Operations require administrator access. The test plugin prevents its own preview, repair and run operations from overlapping. It does not coordinate with the stable plugin or external scripts.

## Build and verification

Use the .NET 10 SDK:

```sh
dotnet build Jellyfin.Plugin.SubtitleSorter/Jellyfin.Plugin.SubtitleSorter.csproj -c Release
dotnet run --project tests/CompatibilitySmoke -c Release
```

Release builds disable debug symbols to avoid publishing local build paths. Ship only `Jellyfin.Plugin.SubtitleSorter.Test.dll`, not the test runner or its dependencies. The automated checks cover file handling, preview, language filtering, conflict handling, repair, disabled defaults, administrator authorization metadata, embedded settings and execution against a mocked Jellyfin library.
