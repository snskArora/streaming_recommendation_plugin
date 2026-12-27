using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.RatingsRecs.Compat;
using Jellyfin.Plugin.RatingsRecs.Configuration;
using Jellyfin.Plugin.RatingsRecs.Quiz;
using Jellyfin.Plugin.RatingsRecs.Ratings;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using RatingsRecs.Plugin.Tests.Support;
using Xunit;

namespace RatingsRecs.Plugin.Tests;

public sealed class QuizServiceTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private readonly User _user = new("viewer", "Jellyfin.Server.Implementations.Users.DefaultAuthenticationProvider", "Jellyfin.Server.Implementations.Users.DefaultPasswordResetProvider");
    private readonly FixedConfig _config = new();
    private readonly ManualTimeProvider _clock = new(new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero));
    private readonly List<BaseItem> _items = [];
    private readonly List<Guid> _recomputed = [];
    private readonly RatingStore _store;
    private readonly QuizService _quiz;
    private bool _listWithoutImages;
    private DateTime? _computedAt;

    public QuizServiceTests()
    {
        for (var i = 0; i < 60; i++)
        {
            _items.Add(Film("Film " + i, "Genre " + (i % 12), 1960 + i, 5 + (i % 5)));
        }

        _store = new RatingStore(_dir.Path, NullLogger<RatingStore>.Instance, _clock);
        _quiz = new QuizService(
            new ListLibrary(_items, () => _listWithoutImages),
            new OneUser(_user),
            _store,
            _config,
            _clock,
            (user, id, value) =>
            {
                _store.SetExplicit(user.Id, id, "Movie", value);
                return true;
            },
            (user, id) => _store.Remove(user.Id, id),
            _ => [],
            _recomputed.Add,
            _ => _computedAt);
    }

    public void Dispose() => _dir.Dispose();

    private static Movie Film(string name, string genre, int year, float rating, bool image = true) => new()
    {
        Id = Guid.NewGuid(),
        Name = name,
        Genres = [genre],
        ProductionYear = year,
        CommunityRating = rating,
        Overview = "  A  long\noverview. ",
        ImageInfos = image ? [new ItemImageInfo { Type = ImageType.Primary, Path = "/poster.jpg" }] : [],
    };

    [Fact]
    public void NewUser_IsPrompted_AndNextOpensTheQuizWithSixTitles()
    {
        Assert.True(_quiz.State(_user).Prompt);
        Assert.Equal(QuizStatuses.New, _quiz.State(_user).Status);

        var next = _quiz.Next(_user, 6);

        Assert.Equal(QuizStatuses.Open, next.Status);
        Assert.Equal(6, next.Cards.Count);
        Assert.Equal("A long overview.", next.Cards[0].Overview);
        Assert.Equal(10, next.Target);
        Assert.Equal(30, next.MaxCards);
    }

    [Fact]
    public void ExistingUserWithRatings_IsPromptedToo()
    {
        _store.SetExplicit(_user.Id, _items[0].Id, "Movie", 3);
        _store.SetExplicit(_user.Id, _items[1].Id, "Movie", -3);

        Assert.True(_quiz.State(_user).Prompt);
        Assert.DoesNotContain(_quiz.Next(_user, 12).Cards, c => c.ItemId == _items[0].Id || c.ItemId == _items[1].Id);
    }

    [Fact]
    public void AQuizLeftWithoutAnswerOrLater_OpensAgainOnTheNextVisit()
    {
        var cards = _quiz.Next(_user, 6).Cards;
        _quiz.Answer(_user, cards[0].ItemId, "1");
        _clock.Advance(TimeSpan.FromDays(40));

        Assert.True(_quiz.State(_user).Prompt);
        Assert.Equal(cards[1].ItemId, _quiz.Next(_user, 6).Cards[0].ItemId);
    }

    [Fact]
    public void QuizOff_OrNoLibraryChosen_NeverPrompts()
    {
        _config.Current.QuizEnabled = false;
        Assert.False(_quiz.State(_user).Prompt);
        Assert.Empty(_quiz.Next(_user, 6).Cards);

        _config.Current.QuizEnabled = true;
        _config.Current.IncludedLibraryIds = [];
        Assert.False(_quiz.State(_user).Prompt);
        Assert.Empty(_quiz.Next(_user, 6).Cards);
        Assert.Equal(QuizStatuses.New, _quiz.State(_user).Status);
    }

    [Fact]
    public void AReload_ResumesOnTheSameTitles()
    {
        var first = _quiz.Next(_user, 6).Cards.Select(c => c.ItemId).ToList();
        _quiz.Answer(_user, first[0], "1");

        Assert.Equal(first.Skip(1), _quiz.Next(_user, 6).Cards.Select(c => c.ItemId));
    }

    [Fact]
    public void ALevel_RatesTheTitle_UnseenDoesNot_AndBothCountAsShown()
    {
        var cards = _quiz.Next(_user, 6).Cards;

        _quiz.Answer(_user, cards[0].ItemId, "3");
        var state = _quiz.Answer(_user, cards[1].ItemId, "unseen")!;

        Assert.Equal(3, _store.Get(_user.Id, cards[0].ItemId)!.Value);
        Assert.Null(_store.Get(_user.Id, cards[1].ItemId));
        Assert.Equal(1, state.Rated);
        Assert.Equal(2, state.Shown);
    }

    [Fact]
    public void AnswersOutsideTheHandedOutTitles_OrInvalid_AreRefused()
    {
        var cards = _quiz.Next(_user, 6).Cards;

        Assert.Null(_quiz.Answer(_user, _items.First(i => cards.All(c => c.ItemId != i.Id)).Id, "1"));
        Assert.Null(_quiz.Answer(_user, cards[0].ItemId, "2"));
        Assert.Null(_quiz.Answer(_user, cards[0].ItemId, null));
        Assert.Empty(_store.GetAll(_user.Id));
    }

    [Fact]
    public void Undo_RemovesTheLastRating_AndAsksTheTitleAgain()
    {
        var cards = _quiz.Next(_user, 6).Cards;
        _quiz.Answer(_user, cards[0].ItemId, "-3");

        var undone = _quiz.Undo(_user);

        Assert.Null(_store.Get(_user.Id, cards[0].ItemId));
        Assert.Equal(cards[0].ItemId, undone.Cards[0].ItemId);
        Assert.Equal(0, undone.Shown);
        Assert.False(undone.CanUndo);
    }

    [Fact]
    public void TenRatings_EndTheRun_KeepGoingContinuesUpToForty()
    {
        Rate(10);
        var ended = _quiz.Next(_user, 6);
        Assert.True(ended.Ended);
        Assert.Empty(ended.Cards);
        Assert.True(ended.CanExtend);

        _quiz.Finish(_user, "extend");
        Rate(30);

        var state = _quiz.Next(_user, 6);
        Assert.True(state.Ended);
        Assert.Equal(40, state.Shown);
        Assert.False(state.CanExtend);
    }

    [Fact]
    public void ThirtyTitlesWithoutTenRatings_EndTheRun()
    {
        for (var i = 0; i < 30; i++)
        {
            _quiz.Answer(_user, _quiz.Next(_user, 6).Cards[0].ItemId, "unseen");
        }

        var state = _quiz.Next(_user, 6);
        Assert.True(state.Ended);
        Assert.Equal(0, state.Rated);
        Assert.Empty(_store.GetAll(_user.Id));
    }

    [Fact]
    public void Done_RecomputesTheUserAtOnce_AndNeverPromptsAgain()
    {
        Rate(10);

        Assert.Equal(QuizStatuses.Done, _quiz.Finish(_user, "done")!.Status);

        Assert.Equal(new[] { _user.Id, _user.Id }, _recomputed);
        Assert.False(_quiz.State(_user).Prompt);
    }

    [Fact]
    public void TenRatings_CountAsTaken_EvenWithoutDone_AndRecomputeAtOnce()
    {
        Rate(9);
        Assert.Empty(_recomputed);
        Assert.True(_quiz.State(_user).Prompt);

        Rate(1);

        Assert.Equal(new[] { _user.Id }, _recomputed);
        var state = _quiz.State(_user);
        Assert.True(state.Completed);
        Assert.False(state.Prompt);
        Assert.Equal(QuizStatuses.Open, state.Status);
    }

    [Fact]
    public void ARetakeLeftUnfinished_NeverOpensByItself()
    {
        Rate(10);
        _quiz.Finish(_user, "done");

        _quiz.Restart(_user);
        Rate(3);
        _clock.Advance(TimeSpan.FromDays(10));

        Assert.False(_quiz.State(_user).Prompt);
        Assert.True(_quiz.State(_user).Completed);
    }

    [Fact]
    public void Ready_OnceTheRecommendationsWereComputedAfterTheQuiz()
    {
        _computedAt = _clock.GetUtcNow().UtcDateTime;
        _clock.Advance(TimeSpan.FromSeconds(5));
        Rate(10);
        Assert.False(_quiz.Finish(_user, "done")!.Ready);

        _computedAt = _clock.GetUtcNow().UtcDateTime;

        Assert.True(_quiz.State(_user).Ready);
    }

    [Fact]
    public void MaybeLater_OneReminderAfterThreeDays_ThenNoMore()
    {
        _quiz.Next(_user, 6);

        Assert.Equal(QuizStatuses.Skipped, _quiz.Finish(_user, "later")!.Status);
        Assert.False(_quiz.State(_user).Prompt);
        _clock.Advance(TimeSpan.FromDays(2.9));
        Assert.False(_quiz.State(_user).Prompt);
        _clock.Advance(TimeSpan.FromDays(0.2));
        Assert.True(_quiz.State(_user).Prompt);

        _quiz.Next(_user, 6);
        Assert.Equal(QuizStatuses.Dismissed, _quiz.Finish(_user, "later")!.Status);
        _clock.Advance(TimeSpan.FromDays(30));
        Assert.False(_quiz.State(_user).Prompt);
        Assert.Null(_quiz.Finish(_user, "whatever"));
    }

    // A request sent before "Maybe later" and answered after it (a slow connection) must not bring the quiz back.
    [Fact]
    public void MaybeLater_IsNotUndoneByALateRequestForTitles()
    {
        _quiz.Next(_user, 6);
        _quiz.Finish(_user, "later");

        var late = _quiz.Next(_user, 6);

        Assert.Equal(QuizStatuses.Skipped, late.Status);
        Assert.Empty(late.Cards);
        Assert.False(_quiz.State(_user).Prompt);

        _clock.Advance(TimeSpan.FromDays(3.1));
        var reminded = _quiz.Next(_user, 6);
        Assert.Equal(QuizStatuses.Open, reminded.Status);
        Assert.Equal(6, reminded.Cards.Count);
    }

    [Fact]
    public void Retake_AsksOnlyUnratedTitles_AndKeepsTheOldRatings()
    {
        Rate(10);
        _quiz.Finish(_user, "done");
        var rated = _store.GetAll(_user.Id).Select(r => r.ItemId).ToHashSet();

        var retake = _quiz.Restart(_user);

        Assert.Equal(QuizStatuses.Open, retake.Status);
        Assert.Equal(2, retake.Run);
        Assert.Equal(0, retake.Rated);
        Assert.NotEmpty(retake.Cards);
        Assert.DoesNotContain(retake.Cards, c => rated.Contains(c.ItemId));
        Assert.Equal(10, _store.GetAll(_user.Id).Count);
    }

    [Fact]
    public void TitlesWithoutAPoster_AreNeverAsked()
    {
        _items.Clear();
        _items.Add(Film("No poster", "Drama", 2000, 9, image: false));

        var state = _quiz.Next(_user, 6);

        Assert.Empty(state.Cards);
        Assert.True(state.Ended);
    }

    // The plugin lists the library without image data (docs/REVIEW.md PERF-2): the poster must be read from the item itself.
    [Fact]
    public void LibraryListWithoutImageData_StillGivesTitles()
    {
        _listWithoutImages = true;

        var state = _quiz.Next(_user, 6);

        Assert.Equal(6, state.Cards.Count);
        Assert.False(state.Ended);
    }

    // Quiz bookkeeping is not a rating: opening, skipping a title and postponing leave the recommendations alone.
    [Fact]
    public void OnlyARatingAsksForNewRecommendations()
    {
        var changes = 0;
        _store.RatingsChanged += (_, _) => changes++;

        var cards = _quiz.Next(_user, 6).Cards;
        Assert.NotNull(_quiz.Answer(_user, cards[0].ItemId, QuizStatuses.Unseen));
        Assert.NotNull(_quiz.Finish(_user, "later"));
        Assert.Equal(0, changes);

        var first = _quiz.Restart(_user).Cards[0].ItemId;
        Assert.NotNull(_quiz.Answer(_user, first, "3"));
        Assert.Equal(1, changes);
    }

    [Fact]
    public void TheQuizSurvivesAReloadOfTheStore()
    {
        var cards = _quiz.Next(_user, 6).Cards;
        _quiz.Answer(_user, cards[0].ItemId, "1");

        var reloaded = new RatingStore(_dir.Path, NullLogger<RatingStore>.Instance, _clock).GetPreferences(_user.Id).Quiz!;

        Assert.Equal(QuizStatuses.Open, reloaded.Status);
        Assert.Single(reloaded.Answers);
        Assert.Equal(cards.Skip(1).Select(c => c.ItemId), reloaded.Pending);
    }

    // A long random walk through every call in any order, as several tabs and a slow connection would produce:
    // the rules must hold after every step, whatever came before.
    [Theory]
    [InlineData(20261224)]
    [InlineData(1)]
    [InlineData(77)]
    [InlineData(4242)]
    public void AnyOrderOfCalls_KeepsTheRules(int seed)
    {
        var random = new Random(seed);
        string[] answers = ["-3", "-1", "1", "3", "unseen", "unseen", "2", string.Empty, "nonsense"];
        string[] outcomes = ["later", "done", "extend", "other"];
        var everCompleted = false;

        for (var step = 0; step < 2000; step++)
        {
            switch (random.Next(12))
            {
                case 0:
                    _quiz.Restart(_user);
                    break;
                case 1:
                    _quiz.Finish(_user, outcomes[random.Next(outcomes.Length)]);
                    break;
                case 2:
                    _quiz.Undo(_user);
                    break;
                case 3:
                    _clock.Advance(TimeSpan.FromDays(random.Next(5)));
                    break;
                case 4:
                    // An answer for a title that may not have been handed out.
                    _quiz.Answer(_user, _items[random.Next(_items.Count)].Id, answers[random.Next(answers.Length)]);
                    break;
                default:
                    var ratedBefore = _store.GetAll(_user.Id).Select(r => r.ItemId).ToHashSet();
                    var asked = random.Next(-1, 15);
                    var cards = _quiz.Next(_user, asked).Cards;
                    Assert.True(cards.Count <= Math.Clamp(asked, 1, QuizService.MaxBatch));
                    Assert.DoesNotContain(cards, c => ratedBefore.Contains(c.ItemId));
                    Assert.Equal(cards.Count, cards.Select(c => c.ItemId).Distinct().Count());
                    if (cards.Count > 0)
                    {
                        _quiz.Answer(_user, cards[random.Next(cards.Count)].ItemId, answers[random.Next(answers.Length)]);
                    }

                    break;
            }

            var state = _quiz.State(_user);
            var stored = _store.GetPreferences(_user.Id).Quiz ?? new QuizState();
            var rated = _store.GetAll(_user.Id).Select(r => r.ItemId).ToHashSet();
            everCompleted |= state.Completed;

            Assert.Equal(everCompleted, state.Completed);
            Assert.False(state.Completed && state.Prompt);
            Assert.Equal(stored.Answers.Count(a => a.IsRating), state.Rated);
            Assert.Equal(stored.Answers.Count, state.Shown);
            Assert.True(state.Shown <= 40);
            Assert.Equal(stored.Answers.Count, stored.Answers.Select(a => a.ItemId).Distinct().Count());
            Assert.All(stored.Answers.Where(a => a.IsRating), a => Assert.Contains(a.ItemId, rated));
            Assert.DoesNotContain(stored.Pending, id => stored.Answers.Any(a => a.ItemId == id));
            Assert.DoesNotContain(stored.Pending, rated.Contains);

            // Nearly everything is rated: start over with an empty slate, so that the walk keeps finding titles.
            if (rated.Count > 50)
            {
                foreach (var id in rated)
                {
                    _store.Remove(_user.Id, id);
                }

                _quiz.Restart(_user);
            }
        }

        Assert.True(everCompleted);
    }

    private void Rate(int count)
    {
        for (var i = 0; i < count; i++)
        {
            Assert.NotNull(_quiz.Answer(_user, _quiz.Next(_user, 6).Cards[0].ItemId, "1"));
        }
    }

    private sealed class FixedConfig : IPluginConfigProvider
    {
        public PluginConfiguration Current { get; } = new() { QuizEnabled = true, IncludedLibraryIds = ["library"] };
    }

    private sealed class OneUser(User user) : IUserGateway
    {
        public User? GetUser(Guid id) => id == user.Id ? user : null;

        public IReadOnlyList<User> GetUsers() => [user];

        public bool IsAdministrator(User user) => false;
    }

    private sealed class ListLibrary(List<BaseItem> all, Func<bool> withoutImages) : ILibraryGateway
    {
        public BaseItem? GetItem(Guid id) => all.FirstOrDefault(i => i.Id == id);

        public IReadOnlyList<BaseItem> GetItems(User? user, IReadOnlyList<BaseItemKind> kinds, bool? isFavorite = null, bool? isPlayed = null, bool? isResumable = null, bool withUserData = true)
            => isPlayed == true ? [] : all.Where(i => kinds.Contains(i.GetBaseItemKind())).Select(i => withoutImages() ? Bare(i) : i).ToList();

        private static BaseItem Bare(BaseItem item) => new Movie
        {
            Id = item.Id,
            Name = item.Name,
            Genres = item.Genres,
            ProductionYear = item.ProductionYear,
            CommunityRating = item.CommunityRating,
        };

        public bool IsVisible(BaseItem item, User user) => true;

        public IReadOnlyDictionary<Guid, IReadOnlyList<PersonInfo>> GetPeople(IReadOnlyList<BaseItem> items) => new Dictionary<Guid, IReadOnlyList<PersonInfo>>();

        public IReadOnlyList<Guid> GetLibraryIds(BaseItem item) => [];
    }
}
