using System.Text.Json;
using LabPet.Client.ViewModels;
using LabPet.Shared.Models;
using Xunit;

namespace LabPet.Tests;

public sealed class FriendLevelDisplayTests
{
    [Fact]
    public void OnlineLevelOverridesCacheAndRefreshes()
    {
        var friend = new FriendEntry { LastKnownLevel = 3 };
        var peer = new PeerSnapshot { Level = 12 };
        Assert.Equal("Lv.12", new FriendListItemViewModel(friend, peer, false, false).LevelText);
        peer.Level = 13;
        Assert.Equal("Lv.13", new FriendListItemViewModel(friend, peer, false, false).LevelText);
    }

    [Fact]
    public void OfflineCacheSurvivesStorageAndClone()
    {
        var json = JsonSerializer.Serialize(new FriendEntry { LastKnownLevel = 42 });
        var friend = JsonSerializer.Deserialize<FriendEntry>(json)!.Clone();
        Assert.Equal("Lv.42 · 마지막 확인", new FriendListItemViewModel(friend, null, false, false).LevelText);
    }

    [Fact]
    public void LegacyFriendDoesNotInventLevel()
    {
        var friend = JsonSerializer.Deserialize<FriendEntry>("{}")!;
        Assert.Equal("레벨 미확인", new FriendListItemViewModel(friend, null, false, false).LevelText);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(100)]
    [InlineData(int.MaxValue)]
    public void InvalidLevelIsNotDisplayed(int level)
    {
        var friend = new FriendEntry { LastKnownLevel = level };
        Assert.Null(new FriendListItemViewModel(friend, null, false, false).Level);
        Assert.Null(new FriendListItemViewModel(friend, new PeerSnapshot { Level = level }, false, false).Level);
    }
}
