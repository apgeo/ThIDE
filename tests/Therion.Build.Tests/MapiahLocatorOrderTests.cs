// The Flathub Mapiah build (io.github.rsevero.mapiah) is frozen at 0.3.0 and has no filesystem
// permission, so it cannot open the sketch it is launched with. Auto-detection must prefer the
// official flatpak and any native install over it.

using System;
using System.IO;
using System.Linq;
using Therion.Build;

namespace Therion.Build.Tests;

public class MapiahLocatorOrderTests
{
    private const string Official = "org.mapiah.mapiah";
    private const string Flathub = "io.github.rsevero.mapiah";

    [Fact]
    public void Official_flatpak_is_tried_before_the_flathub_build()
    {
        var paths = ExternalToolLocator.LinuxMapiahCandidatePaths("/home/u").ToList();

        int lastOfficial = paths.FindLastIndex(p => p.EndsWith(Official));
        int firstFlathub = paths.FindIndex(p => p.EndsWith(Flathub));
        Assert.True(lastOfficial >= 0 && firstFlathub >= 0);
        Assert.True(lastOfficial < firstFlathub);
    }

    [Fact]
    public void Native_installs_are_tried_before_the_flathub_build()
    {
        var paths = ExternalToolLocator.LinuxMapiahCandidatePaths("/home/u").ToList();

        int firstFlathub = paths.FindIndex(p => p.EndsWith(Flathub));
        Assert.True(paths.IndexOf("/usr/bin/mapiah") < firstFlathub);
        Assert.True(paths.IndexOf("/usr/local/bin/mapiah") < firstFlathub);
    }

    [Fact]
    public void Both_flatpak_ids_are_looked_for_system_and_user_wide()
    {
        var paths = ExternalToolLocator.LinuxMapiahCandidatePaths("/home/u").ToList();

        foreach (var id in new[] { Official, Flathub })
        {
            Assert.Contains("/var/lib/flatpak/exports/bin/" + id, paths);
            Assert.Contains(System.IO.Path.Combine("/home/u", ".local/share/flatpak/exports/bin/" + id), paths);
        }
    }

    [Fact]
    public void Without_a_home_folder_only_system_locations_are_listed()
    {
        var paths = ExternalToolLocator.LinuxMapiahCandidatePaths(null).ToList();

        Assert.DoesNotContain(paths, p => p.Contains(".local"));
        Assert.Equal(Official, System.IO.Path.GetFileName(paths[0]));
    }
}

public class MapiahAppImageLocatorTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "thide-mapiah-" + Guid.NewGuid().ToString("N"));

    public MapiahAppImageLocatorTests() => Directory.CreateDirectory(Path.Combine(_home, "Applications"));

    public void Dispose() { try { Directory.Delete(_home, recursive: true); } catch (IOException) { } }

    private string Touch(string name)
    {
        var p = Path.Combine(_home, "Applications", name);
        File.WriteAllText(p, "");
        return p;
    }

    [Fact]
    public void Release_appimages_are_listed_newest_version_first()
    {
        var old = Touch("Mapiah-1.0.2-linux-x86_64.AppImage");
        var newest = Touch("Mapiah-1.10.0-linux-x86_64.AppImage");
        var mid = Touch("Mapiah-1.2.0-linux-x86_64.AppImage");
        Touch("Other-9.9.9.AppImage");

        var found = ExternalToolLocator.AppImagesNewestFirst(Path.Combine(_home, "Applications")).ToList();

        Assert.Equal(new[] { newest, mid, old }, found);
    }

    [Fact]
    public void Appimages_come_after_native_installs_and_before_the_flathub_build()
    {
        var appImage = Touch("Mapiah-1.2.0-linux-x86_64.AppImage");

        var paths = ExternalToolLocator.LinuxMapiahCandidatePaths(_home).ToList();

        int at = paths.IndexOf(appImage);
        Assert.True(at > paths.IndexOf("/usr/local/bin/mapiah"));
        Assert.True(at < paths.FindIndex(p => p.EndsWith("io.github.rsevero.mapiah")));
    }

    [Fact]
    public void A_missing_folder_yields_no_appimages()
        => Assert.Empty(ExternalToolLocator.AppImagesNewestFirst(Path.Combine(_home, "nope")));

    [Fact]
    public void Mac_candidates_cover_the_dmg_bundle_name_and_the_user_applications_folder()
    {
        // Path.Combine writes '\\' when the tests run on Windows; these are macOS paths, so compare with '/'.
        var paths = ExternalToolLocator.MacMapiahCandidatePaths("/Users/u").Select(p => p.Replace('\\', '/')).ToList();

        Assert.Contains("/Applications/mapiah.app/Contents/MacOS/mapiah", paths);
        Assert.Contains("/Applications/Mapiah.app/Contents/MacOS/Mapiah", paths);   // Mapiah 1.3.0 and later
        Assert.Contains("/Users/u/Applications/mapiah.app/Contents/MacOS/mapiah", paths);
        Assert.StartsWith("/Applications/", paths[0]);
    }
}
