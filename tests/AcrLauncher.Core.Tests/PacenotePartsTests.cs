using AcrLauncher.Core;

namespace AcrLauncher.Core.Tests;

/// <summary>A full version's pacenotes and its shorter variants': which follow it, and what switching, renaming and deleting do.</summary>
public class PacenotePartsTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("acrl-notes").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    PacenoteEdit Add(string variant, string name, bool on = true, bool own = false)
    {
        var e = new PacenoteEdit { Table = "/Game/T/DT_" + variant, Variant = variant, Name = name, Enabled = on, Own = own, Calls = [new() { Tokens = ["Left1"] }] };
        PacenoteEdits.Save(e, _dir);
        return e;
    }
    string On(string variant) => PacenoteEdits.Active("/Game/T/DT_" + variant, _dir)?.Name ?? "-";

    [Theory]
    [InlineData("GreeceS4LoutrakiCut1Forward", "GreeceS4LoutrakiFullForward")]
    [InlineData("AlsaceS2MunsterShort2Reverse", "AlsaceS2MunsterFullReverse")]
    [InlineData("SwedenS3FredriksbergCu1Reverse", "SwedenS3FredriksbergFullReverse")] // the game's own row name
    [InlineData("GreeceS4LoutrakiFullForward", null)]
    [InlineData("GCStageForward", null)]
    public void A_part_knows_its_full_version(string variant, string? full) => Assert.Equal(full, PacenoteVariants.FullOf(variant));

    [Fact]
    public void Parts_that_follow_are_not_listed_and_hand_edited_ones_are()
    {
        Add("SFullForward", "Fix"); Add("SCut1Forward", "Fix"); Add("SCut2Forward", "Fix", own: true); Add("SCut1Reverse", "Fix"); Add("SCut3Forward", "Else");
        Assert.Equal(["SCut1Reverse", "SCut2Forward", "SCut3Forward", "SFullForward"],
            PacenoteVariants.Listed(PacenoteEdits.All(_dir)).Select(e => e.Variant).Order().ToArray());
    }

    [Fact]
    public void Switching_a_full_version_switches_its_parts_but_not_a_parts_own_notes()
    {
        var full = Add("SFullForward", "Fix", on: false);
        Add("SCut1Forward", "Fix", on: false);
        Add("SCut2Forward", "Fix", on: false); Add("SCut2Forward", "Mine", own: true);
        PacenoteEdits.Switch(full, true, _dir);
        Assert.Equal(("Fix", "Fix", "Mine"), (On("SFullForward"), On("SCut1Forward"), On("SCut2Forward")));
        PacenoteEdits.Switch(full, false, _dir);
        Assert.Equal(("-", "-", "Mine"), (On("SFullForward"), On("SCut1Forward"), On("SCut2Forward")));
    }

    [Fact]
    public void Renaming_and_deleting_take_the_parts_along()
    {
        var full = Add("SFullForward", "Fix"); Add("SCut1Forward", "Fix"); Add("SCut2Forward", "Fix", own: true); Add("SCut1Forward", "Taken", on: false);
        Assert.NotNull(PacenoteEdits.Rename(full, "Taken", _dir)); // a part has one called that: nothing changes
        Assert.Equal("Fix", full.Name);
        Assert.Null(PacenoteEdits.Rename(full, "New", _dir));
        Assert.Equal(("New", "New", "Fix"), (On("SFullForward"), On("SCut1Forward"), On("SCut2Forward")));
        Assert.Null(PacenoteEdits.Rename(full, "NEW", _dir)); // another case is the same file
        Assert.Equal("NEW", On("SFullForward"));
        PacenoteEdits.DeleteWithParts(full, _dir);
        Assert.Equal(["Fix", "Taken"], PacenoteEdits.All(_dir).Select(e => e.Name).Order().ToArray());
    }
}
