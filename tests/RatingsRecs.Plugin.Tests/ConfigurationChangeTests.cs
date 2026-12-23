using System;
using Jellyfin.Plugin.RatingsRecs.Configuration;
using Jellyfin.Plugin.RatingsRecs.Recommendations;
using Xunit;

namespace RatingsRecs.Plugin.Tests;

/// <summary>
/// Saving the settings recomputes everybody only when something the engine uses changed (docs/REVIEW.md PERF-3).
/// </summary>
public class ConfigurationChangeTests
{
    [Theory]
    [InlineData(nameof(PluginConfiguration.HomeRowSize))]
    [InlineData(nameof(PluginConfiguration.ShowMenuEntry))]
    [InlineData(nameof(PluginConfiguration.ReorderHomeSections))]
    [InlineData(nameof(PluginConfiguration.QuizEnabled))]
    [InlineData(nameof(PluginConfiguration.QuizTargetRatings))]
    [InlineData(nameof(PluginConfiguration.QuizWeightPlayed))]
    [InlineData(nameof(PluginConfiguration.QuizPicksCollection))]
    [InlineData(nameof(PluginConfiguration.NameGood))]
    [InlineData(nameof(PluginConfiguration.OverrideSuggestions))]
    [InlineData(nameof(PluginConfiguration.SimilarProviderLibraryIds))]
    public void PresentationSettings_DoNotRecompute(string setting)
    {
        Assert.False(RecomputeScheduler.AffectsRecommendations(new PluginConfiguration(), Changed(setting)));
    }

    [Theory]
    [InlineData(nameof(PluginConfiguration.WeightGenre))]
    [InlineData(nameof(PluginConfiguration.SeriesRatingMode))]
    [InlineData(nameof(PluginConfiguration.ValueGood))]
    [InlineData(nameof(PluginConfiguration.FavoriteFromOtherClientsCounts))]
    [InlineData(nameof(PluginConfiguration.ColdStartThreshold))]
    [InlineData(nameof(PluginConfiguration.Enabled))]
    public void EngineSettings_Recompute(string setting)
    {
        Assert.True(RecomputeScheduler.AffectsRecommendations(new PluginConfiguration(), Changed(setting)));
    }

    [Fact]
    public void SavingTheSameSettings_DoesNotRecompute()
    {
        Assert.False(RecomputeScheduler.AffectsRecommendations(new PluginConfiguration(), new PluginConfiguration()));
    }

    private static PluginConfiguration Changed(string setting)
    {
        var configuration = new PluginConfiguration();
        var property = typeof(PluginConfiguration).GetProperty(setting)!;
        object value = property.GetValue(configuration) switch
        {
            bool b => !b,
            int i => i + 1,
            double d => d + 0.5,
            string[] => new[] { "a" },
            string s => s + "x",
            _ => throw new InvalidOperationException(setting),
        };
        property.SetValue(configuration, value);
        return configuration;
    }
}
