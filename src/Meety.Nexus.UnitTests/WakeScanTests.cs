using Meety.Nexus.Server.Notifications;

namespace Meety.Nexus.UnitTests;

/// <summary>The push worker reads its candidates a few pages a round and goes on where it stopped, so a front of
/// devices tried already cannot hold back later ones.</summary>
public sealed class WakeScanTests
{
    [Fact]
    public async Task Rounds_GoOnWhereTheLastStopped_AndWrapAround()
    {
        List<int> read = [];
        int from = 0;
        for (int round = 0; round < 3; round++)
        {
            from = await NotificationWorker.ScanAsync(from, 3, page => Page(read, page, pages: 7), () => true);
        }

        Assert.Equal([0, 1, 2, 3, 4, 5, 6, 0, 1], read); // The candidates after the third page are reached.
        Assert.Equal(2, from);
    }

    [Fact]
    public async Task FewPages_AreReadFromTheStart_EveryRound()
    {
        List<int> read = [];
        int from = await NotificationWorker.ScanAsync(0, 10, page => Page(read, page, pages: 2), () => true);
        from = await NotificationWorker.ScanAsync(from, 10, page => Page(read, page, pages: 2), () => true);
        Assert.Equal([0, 1, 0, 1], read);
        Assert.Equal(0, from);
    }

    [Fact]
    public async Task AFullCircle_EndsTheRound_AndBeginsAtTheStartNextTime()
    {
        List<int> read = [];
        int from = await NotificationWorker.ScanAsync(2, 10, page => Page(read, page, pages: 4), () => true);
        Assert.Equal([2, 3, 0, 1], read);
        Assert.Equal(0, from);
    }

    [Fact]
    public async Task WithoutRoom_ItStops_AndBeginsThereNextTime()
    {
        List<int> read = [];
        int room = 2;
        int from = await NotificationWorker.ScanAsync(0, 10, page => Page(read, page, pages: 9), () => room-- > 0);
        Assert.Equal([0, 1], read);
        Assert.Equal(2, from);
    }

    private static Task<bool> Page(List<int> read, int page, int pages)
    {
        read.Add(page);
        return Task.FromResult(page < pages - 1);
    }
}
