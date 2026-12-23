using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.RatingsRecs.Quiz;
using Xunit;

namespace RatingsRecs.Plugin.Tests;

public sealed class QuizPickerTests
{
    private static readonly QuizPickerOptions Options = new() { CurrentYear = 2026, Seed = 7 };

    private static QuizCandidate Title(int n, string genre = "Drama", int year = 2020, double rating = 5, bool series = false, double played = 0, int? finished = null, bool picks = false)
        => new()
        {
            Id = new Guid(n, 0, 0, new byte[8]),
            IsSeries = series,
            MainGenre = genre,
            Year = year,
            CommunityRating = rating,
            PlayedShare = played,
            FinishedRank = finished,
            InPicks = picks,
        };

    private static QuizAnswer Answered(string answer, string genre = "Drama") => new() { ItemId = Guid.NewGuid(), Answer = answer, Genre = genre };

    [Fact]
    public void Score_WeighsRatingPopularityAndRecency()
    {
        // 0.45 x 0.8 + 0.35 x 0.5 + 0.20 x (1 - 15/30).
        Assert.Equal(0.635, QuizPicker.Score(Title(1, year: 2011, rating: 8, played: 0.5), Options), 6);
        Assert.Equal(0.20, QuizPicker.Score(Title(2, year: 2026, rating: 0), Options), 6);
        Assert.Equal(0, QuizPicker.Score(Title(3, year: 1980, rating: 0), Options), 6);
    }

    [Fact]
    public void Batch_HasAtMostTwoPerGenreAndPerDecade()
    {
        var pool = Enumerable.Range(1, 6).Select(i => Title(i, "Action", 2020 + (i % 5), 9)).ToList();
        pool.AddRange(Enumerable.Range(10, 6).Select(i => Title(i, "Genre" + i, 1900 + (i * 10), 5)));

        var batch = QuizPicker.NextBatch(pool, [], Options with { SeriesShare = 0 }, 6).Select(id => pool.Single(c => c.Id == id)).ToList();

        Assert.Equal(6, batch.Count);
        Assert.Equal(2, batch.Count(c => c.MainGenre == "Action"));
        Assert.True(batch.GroupBy(c => c.Year / 10).All(g => g.Count() <= 2));
    }

    [Fact]
    public void Batch_IsFilledEvenWhenTheLimitsCannotBeMet()
    {
        var pool = Enumerable.Range(1, 8).Select(i => Title(i)).ToList();

        Assert.Equal(6, QuizPicker.NextBatch(pool, [], Options, 6).Count);
    }

    [Fact]
    public void Batch_HoldsAboutOneSeriesInFour()
    {
        var pool = Enumerable.Range(1, 20).Select(i => Title(i, "G" + i, 1900 + (i * 5), 5)).ToList();
        pool.AddRange(Enumerable.Range(30, 20).Select(i => Title(i, "S" + i, 1900 + (i * 2), 9, series: true)));

        var batch = QuizPicker.NextBatch(pool, [], Options, 8).Select(id => pool.Single(c => c.Id == id)).ToList();

        Assert.Equal(2, batch.Count(c => c.IsSeries));
        Assert.Equal(6, batch.Count(c => !c.IsSeries));
    }

    [Fact]
    public void FinishedTitlesComeFirst_NewestFirst_ThenQuizPicks_ThenTheRest()
    {
        var pool = new List<QuizCandidate>
        {
            Title(1, "A", 1950, 9.9),
            Title(2, "B", 1960, 1, picks: true),
            Title(3, "C", 1970, 1, finished: 1),
            Title(4, "D", 1980, 1, finished: 0),
        };

        var batch = QuizPicker.NextBatch(pool, [], Options, 4);

        Assert.Equal(new[] { pool[3].Id, pool[2].Id, pool[1].Id, pool[0].Id }, batch);
    }

    [Fact]
    public void TwoDislikesInAGenre_DropItForTheRun()
    {
        var pool = new List<QuizCandidate> { Title(1, "Horror", 2020, 9), Title(2, "Comedy", 2010, 2) };
        var history = new[] { Answered("-3", "Horror"), Answered("1", "Horror"), Answered("-3", "horror") };

        Assert.Equal(new[] { pool[1].Id }, QuizPicker.NextBatch(pool, history, Options, 6));
        Assert.Equal(2, QuizPicker.NextBatch(pool, history.Take(2).ToList(), Options, 6).Count);
    }

    [Fact]
    public void ThreeUnseenInARow_OnlyTheTopFifthByScoreIsAsked()
    {
        var pool = Enumerable.Range(1, 50).Select(i => Title(i, "G" + i, 1900 + i, i / 5.0)).ToList();
        var history = new[] { Answered("1"), Answered("unseen"), Answered("unseen"), Answered("unseen") };

        var batch = QuizPicker.NextBatch(pool, history, Options, 6);
        var top = pool.OrderByDescending(c => QuizPicker.Score(c, Options)).Take(10).Select(c => c.Id).ToHashSet();

        Assert.Equal(6, batch.Count);
        Assert.All(batch, id => Assert.Contains(id, top));
    }

    [Fact]
    public void SameSeed_SameOrder_AnotherSeed_AnotherOrder()
    {
        var pool = Enumerable.Range(1, 40).Select(i => Title(i, "G" + i, 1900 + (i * 3), 7)).ToList();

        var first = QuizPicker.NextBatch(pool, [], Options, 6);

        Assert.Equal(first, QuizPicker.NextBatch(pool.AsEnumerable().Reverse().ToList(), [], Options, 6));
        Assert.NotEqual(first, QuizPicker.NextBatch(pool, [], Options with { Seed = 8 }, 6));
    }

    [Fact]
    public void EmptyPool_GivesNothing()
    {
        Assert.Empty(QuizPicker.NextBatch([], [], Options, 6));
    }
}
