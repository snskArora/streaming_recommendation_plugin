using System;
using System.Net.Mime;
using System.Threading.Tasks;
using Jellyfin.Plugin.RatingsRecs.Quiz;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.RatingsRecs.Api;

/// <summary>
/// Taste quiz endpoints. The user comes from the token; administrators may target another user.
/// </summary>
[ApiController]
[Authorize]
[RequiresEnabled]
[Route("RatingsRecs/Quiz")]
[Produces(MediaTypeNames.Application.Json)]
public class QuizController : ControllerBase
{
    private readonly QuizService _quiz;
    private readonly RequestUserResolver _resolver;

    /// <summary>
    /// Initializes a new instance of the <see cref="QuizController"/> class.
    /// </summary>
    /// <param name="quiz">The quiz service.</param>
    /// <param name="resolver">The request user resolver.</param>
    public QuizController(QuizService quiz, RequestUserResolver resolver)
    {
        _quiz = quiz;
        _resolver = resolver;
    }

    /// <summary>
    /// Gets the quiz status, the progress and whether to open it now.
    /// </summary>
    /// <param name="userId">Optional target user (administrators only).</param>
    /// <returns>The state.</returns>
    [HttpGet("State")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<QuizStateDto>> GetState([FromQuery] Guid? userId)
    {
        var (user, error) = await _resolver.ResolveAsync(this, userId).ConfigureAwait(false);
        return user is null ? error! : _quiz.State(user);
    }

    /// <summary>
    /// Opens the quiz if it is due and gets the next titles.
    /// </summary>
    /// <param name="count">The number of titles (1-12).</param>
    /// <param name="userId">Optional target user (administrators only).</param>
    /// <returns>The state with the titles.</returns>
    [HttpGet("Next")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<QuizStateDto>> GetNext([FromQuery] int count = 6, [FromQuery] Guid? userId = null)
    {
        var (user, error) = await _resolver.ResolveAsync(this, userId).ConfigureAwait(false);
        return user is null ? error! : _quiz.Next(user, count);
    }

    /// <summary>
    /// Records an answer: a level ("-3", "-1", "1", "3"), which rates the title, or "unseen".
    /// </summary>
    /// <param name="request">The answer.</param>
    /// <param name="userId">Optional target user (administrators only).</param>
    /// <returns>The new state.</returns>
    [HttpPost("Answer")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<QuizStateDto>> PostAnswer([FromBody] QuizAnswerRequest request, [FromQuery] Guid? userId)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (user, error) = await _resolver.ResolveAsync(this, userId).ConfigureAwait(false);
        if (user is null)
        {
            return error!;
        }

        var state = _quiz.Answer(user, request.ItemId, request.Answer);
        return state is null ? Problem(statusCode: StatusCodes.Status400BadRequest, detail: "Not a title of the open quiz, or not a valid answer.") : state;
    }

    /// <summary>
    /// Takes back the last answer and its rating.
    /// </summary>
    /// <param name="userId">Optional target user (administrators only).</param>
    /// <returns>The state with the titles, the undone one first.</returns>
    [HttpPost("Undo")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<QuizStateDto>> PostUndo([FromQuery] Guid? userId)
    {
        var (user, error) = await _resolver.ResolveAsync(this, userId).ConfigureAwait(false);
        return user is null ? error! : _quiz.Undo(user);
    }

    /// <summary>
    /// Ends ("done"), postpones ("later") or extends ("extend") the quiz.
    /// </summary>
    /// <param name="request">The outcome.</param>
    /// <param name="userId">Optional target user (administrators only).</param>
    /// <returns>The new state.</returns>
    [HttpPost("Finish")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<QuizStateDto>> PostFinish([FromBody] QuizFinishRequest request, [FromQuery] Guid? userId)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (user, error) = await _resolver.ResolveAsync(this, userId).ConfigureAwait(false);
        if (user is null)
        {
            return error!;
        }

        var state = _quiz.Finish(user, request.Outcome);
        return state is null ? Problem(statusCode: StatusCodes.Status400BadRequest, detail: "outcome must be done, later or extend.") : state;
    }

    /// <summary>
    /// Starts a new run (retake).
    /// </summary>
    /// <param name="userId">Optional target user (administrators only).</param>
    /// <returns>The state with the first titles.</returns>
    [HttpPost("Restart")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<QuizStateDto>> PostRestart([FromQuery] Guid? userId)
    {
        var (user, error) = await _resolver.ResolveAsync(this, userId).ConfigureAwait(false);
        return user is null ? error! : _quiz.Restart(user);
    }
}
