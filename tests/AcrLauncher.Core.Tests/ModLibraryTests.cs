using AcrLauncher.Core;

namespace AcrLauncher.Core.Tests;

/// <summary>The mod library's list: website mods carry the file that was checked, and the launcher tells a download is that file.</summary>
public class ModLibraryTests
{
    [Fact]
    public void Entry_reads_checked_file_and_site()
    {
        var c = ModCatalog.Parse("""
            { "version": 1, "mods": [ { "id": "a", "name": "A", "author": "x", "kind": "stage", "version": "1.2",
              "page": "https://www.overtake.gg/downloads/a", "checked_file": { "file": "A_1.2.zip", "size": 3, "sha256": "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad" } } ] }
            """);
        var e = Assert.Single(c.Mods);
        Assert.Equal("overtake.gg", e.Host);
        Assert.False(ModCatalog.Usable(e.Download));
        Assert.Equal("A_1.2.zip", e.CheckedFile!.File);
    }

    [Fact]
    public void A_mod_has_one_author_or_several_each_with_their_page()
    {
        var c = ModCatalog.Parse("""
            { "mods": [ { "id": "a", "author": "X", "author_url": "https://x.test/" },
                        { "id": "b", "author": "X and Y", "author_url": "https://x.test/", "authors": [ { "name": "X", "url": "https://x.test/" }, { "name": "Y" }, { "name": " " } ] },
                        { "id": "c" }, { "id": "d", "author": "X", "authors": null } ] }
            """);
        string[] made = [.. c.Mods.Select(m => string.Join("|", m.Makers.Select(p => p.Name + "=" + p.Url)))];
        Assert.Equal(["X=https://x.test/", "X=https://x.test/|Y=", "", "X="], made);
    }

    [Fact]
    public void Checked_file_matches_only_the_same_bytes()
    {
        var dir = Directory.CreateTempSubdirectory("acrl-lib");
        try
        {
            var d = new ModCatalog.Download { File = "A.zip", Size = 3, Sha256 = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad" }; // "abc"
            var good = Path.Combine(dir.FullName, "good.zip"); File.WriteAllText(good, "abc");
            var bad = Path.Combine(dir.FullName, "bad.zip"); File.WriteAllText(bad, "abd");
            var longer = Path.Combine(dir.FullName, "long.zip"); File.WriteAllText(longer, "abcd");
            Assert.True(ModCatalog.IsCheckedFile(good, d));
            Assert.False(ModCatalog.IsCheckedFile(bad, d));
            Assert.False(ModCatalog.IsCheckedFile(longer, d));
            Assert.Null(ModCatalog.IsCheckedFile(good, null));
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData("livery", "Skoda Fabia RS Rally2 - Taylor Gill", "Skoda Fabia RS Rally2")]
    [InlineData("livery", "Lancia Delta S4 Evo 1 - ESSO - Costa Brava", "Lancia Delta S4 Evo 1")]
    [InlineData("livery", "Martini", null)]
    [InlineData("car", "Ford Focus WRC - 2001", null)]
    public void A_livery_names_its_car_first(string kind, string name, string? car) =>
        Assert.Equal(car, ModCatalog.CarOf(new() { Kind = kind, Name = name }));

    [Theory]
    [InlineData("", true)]
    [InlineData(null, true)]
    [InlineData("  fabia   GILL ", true)]
    [InlineData("bandit", true)]
    [InlineData("skoda ferratum", true)]
    [InlineData("škoda", true)]
    [InlineData("fabia martini", false)]
    public void The_search_looks_for_every_word_in_name_author_and_description(string? search, bool found) =>
        Assert.Equal(found, ModCatalog.Matches(new() { Name = "Skoda Fabia RS Rally2 - Taylor Gill", Author = "Gui_Bandit", Description = "White and blue, with Ferratum logos." }, search));

    [Fact]
    public void Every_livery_of_the_list_says_its_car() =>
        Assert.All(ModCatalog.Parse(File.ReadAllText(RepoFile("catalog", "mods.json"))).Mods.Where(m => m.Kind == "livery"), m => Assert.NotNull(ModCatalog.CarOf(m)));

    static string RepoFile(params string[] p)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "AcrLauncher.sln"))) d = d.Parent;
        return Path.Combine([d!.FullName, .. p]);
    }

    [Fact]
    public void The_list_of_the_repo_is_sound()
    {
        var c = ModCatalog.Parse(File.ReadAllText(RepoFile("catalog", "mods.json")));
        Assert.NotEmpty(c.Mods);
        Assert.True(string.IsNullOrEmpty(c.Service) || ModLibraryService.Address(c.Service, "") is { Scheme: "https" }, c.Service);
        Assert.Equal(c.Mods.Count, c.Mods.Select(m => m.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (var m in c.Mods)
        {
            Assert.Contains(m.Kind, new[] { "stage", "car", "livery", "sound", "app", "other" });
            Assert.True(ModCatalog.Usable(m.Download) || m.Page.Length > 0 || m.Download == null, m.Id); // neither: "Coming soon"
            Assert.True(string.IsNullOrEmpty(m.AuthorUrl) || ModCatalog.WebLink(m.AuthorUrl) != null, m.Id);
            if (m.Image == null) continue;
            Assert.NotNull(ModCatalog.ImageUrl(m.Image));
            if (!m.Image.Contains("://")) Assert.True(File.Exists(RepoFile("catalog", m.Image)), m.Image);
        }
    }

    [Theory]
    [InlineData("https://example.org/me", true)]
    [InlineData("http://example.org/me", true)]
    [InlineData("file:///C:/Windows/notepad.exe", false)]
    [InlineData("C:\\x.exe", false)]
    [InlineData("steam://run/1", false)]
    [InlineData(null, false)]
    public void Only_web_addresses_are_opened(string? url, bool ok) => Assert.Equal(ok, ModCatalog.WebLink(url) != null);

    [Theory]
    [InlineData("images/a.jpg", true)]
    [InlineData("https://example.org/a.jpg", true)]
    [InlineData("http://example.org/a.jpg", false)]
    [InlineData("file:///C:/a.jpg", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Pictures_come_from_the_repo_or_https_only(string? image, bool ok) => Assert.Equal(ok, ModCatalog.ImageUrl(image) != null);

    [Fact]
    public void Release_notes_become_plain_lines_without_the_install_steps()
    {
        var n = UpdateCheck.ParseNotes("Fixes for **0.1.0**.\r\n\r\n## Fixes\n- Unticking `With night pods` works\n* See [the guide](https://x.y) now\n\n## Update\n1. Download it below\n\n**SHA-256**: `ABC`\n");
        Assert.Equal([
            new(UpdateCheck.NoteKind.Text, "Fixes for 0.1.0."),
            new(UpdateCheck.NoteKind.Heading, "Fixes"),
            new(UpdateCheck.NoteKind.Bullet, "Unticking With night pods works"),
            new UpdateCheck.NoteLine(UpdateCheck.NoteKind.Bullet, "See the guide now"),
        ], n);
        Assert.Empty(UpdateCheck.ParseNotes(null));
    }

    [Fact]
    public void New_settings_default_to_mod_updates_on()
    {
        var s = new LauncherSettings();
        Assert.True(s.AutoUpdateMods);
    }
}
