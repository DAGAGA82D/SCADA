using Shared;

namespace Scada.Hmi.Tests;

public sealed class OverviewTests
{
    static Reading Point(string tag, int station, double? value, Quality quality = Quality.Good) =>
        new(tag, station, value, "", quality, -400, 400);

    // 三站各有資料的正常併網狀態。
    static Reading[] Running() => [
        Point("LT-101", 1, 5), Point("FIRST_OUT", 1, 0), Point("BFP-101A", 1, 1), Point("BFP-101B", 1, 0),
        Point("ST-201", 2, 3600), Point("JT-301", 3, 100), Point("XS-301", 3, 1)];

    static Overview Show(DateTimeOffset time, params Reading[] changes)
    {
        var view = new Overview();
        view.Receive(new Snapshot(time, Running().Select(r => changes.FirstOrDefault(c => c.Tag == r.Tag) ?? r).ToArray()));
        return view;
    }

    static Contact Contact(Overview view, string tag) => view.Contacts.SelectMany(s => s.Inputs).Single(c => c.Tag == tag);

    [Fact]
    public void FutureSampleDoesNotShowRunningAfterClockRollback()
    {
        var view = Show(DateTimeOffset.UtcNow.AddMinutes(1));
        Assert.NotEqual("併網運轉", view.State);
        Assert.False(Overview.IsFresh(DateTimeOffset.UtcNow.AddMinutes(1)));
    }

    [Fact]
    public void RunningPlantShowsNoWarning()
    {
        var view = Show(DateTimeOffset.UtcNow);
        Assert.Equal("併網運轉", view.State);
        Assert.False(view.Warning);
        Assert.StartsWith("100.0 MW", view.Output);
    }

    [Fact]
    public void TripShowsFirstCause()
    {
        var view = Show(DateTimeOffset.UtcNow, Point("FIRST_OUT", 1, 1), Point("XS-301", 3, 0));
        Assert.Equal("已跳機", view.State);
        Assert.Equal("汽鼓水位過低", view.Cause);
        Assert.True(view.Warning);
    }

    [Fact]
    public void UnknownFirstCauseIsNeverShownAsSimplyDisconnected()
    {
        var view = Show(DateTimeOffset.UtcNow, Point("FIRST_OUT", 1, null, Quality.Bad), Point("XS-301", 3, 0));
        Assert.Equal("資料異常", view.State);
        Assert.Equal("資料失效", view.Cause);
    }

    [Theory]
    [InlineData(1, 0, "給水泵 A 運轉")]
    [InlineData(0, 1, "給水泵 B 運轉")]
    [InlineData(1, 1, "給水泵 A＋B 運轉")]
    [InlineData(0, 0, "給水泵全停")]
    public void NotesNameEveryRunningFeedPump(double a, double b, string expected)
    {
        var view = Show(DateTimeOffset.UtcNow, Point("BFP-101A", 1, a), Point("BFP-101B", 1, b));
        Assert.Equal(expected, view.Notes);
    }

    [Fact]
    public void VacuumNoteSaysItIsThePlcSignal()
    {
        var view = new Overview();
        view.Receive(new Snapshot(DateTimeOffset.UtcNow, [.. Running(), Point("VACUUM_ALARM", 2, 1)]));
        Assert.Equal("冷凝器高壓（PLC 12 kPa）", view.Notes);
    }

    [Fact]
    public void BadContactIsUnknownInsteadOfLastValue()
    {
        var view = Show(DateTimeOffset.UtcNow);
        view.Receive(new Snapshot(DateTimeOffset.UtcNow, Running().Select(r => r.Tag == "BFP-101A"
            ? r with { Value = null, Quality = Quality.Bad } : r).ToArray()));
        Assert.Null(Contact(view, "BFP-101A").Active);
        Assert.Equal("失效", view.Panels[0].Status);
    }

    [Fact]
    public void MissingValueCannotLeaveStationOnline()
    {
        var view = Show(DateTimeOffset.UtcNow, Point("JT-301", 3, null));
        Assert.Equal("失效", view.Panels[2].Status);
        Assert.Equal("資料異常", view.State);
    }

    [Fact]
    public void AlreadyExpiredSnapshotNeverAppearsLive()
    {
        var view = Show(DateTimeOffset.UtcNow.AddSeconds(-2.9));
        Assert.All(view.Panels, panel => Assert.Equal("失效", panel.Status));
        Assert.Equal("資料異常", view.State);
    }

    [Fact]
    public async Task OldDataIsMarkedInvalid()
    {
        var view = Show(DateTimeOffset.UtcNow.AddSeconds(-2.7)); // 再過 0.1 秒就超過畫面的 2.8 秒期限
        await Task.Delay(300);
        view.CheckAge();
        Assert.Equal("資料異常", view.State);
        Assert.All(view.Panels, p => Assert.Equal("失效", p.Status));
        Assert.Equal("失效", view.Panels[0].Rows[0].Problem);
        Assert.Null(Contact(view, "BFP-101A").Active);
    }
}
