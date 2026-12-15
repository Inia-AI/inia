using IniaAi.AiConnection.Common;
using IniaAi.AiConnection.Common.ChatConnector;
using Microsoft.Extensions.Logging;

namespace IniaAi.AiConnection.Abstractions;

/// <summary>
/// Provides a reusable base implementation for LLM connectors that need
/// token-based rate limiting and optional concurrency control.
/// </summary>
public abstract class BaseChatConnector
{
    /// <summary>
    /// Controls the maximum allowed tokens in a rolling time window.
    /// </summary>
    protected readonly TokenSlidingWindowRateLimiter TokenRateLimiter;

    /// <summary>
    /// Controls the maximum number of concurrent LLM requests.
    /// </summary>
    protected readonly SemaphoreSlim ConcurrencySemaphore;

    /// <summary>
    /// Initializes the <see cref="BaseChatConnector"/> with a token rate limit and concurrency limit.
    /// </summary>
    /// <param name="logger">Logger for this connector.</param>
    /// <param name="maxConcurrency">Maximum allowed parallel API calls.</param>
    /// <param name="limiter">The input token window shared by every call on the server.</param>
    protected BaseChatConnector(
        ILogger logger,
        int maxConcurrency,
        TokenSlidingWindowRateLimiter limiter)
    {
        TokenRateLimiter = limiter ?? throw new ArgumentNullException(nameof(limiter));
        ConcurrencySemaphore = new SemaphoreSlim(maxConcurrency);
    }

    /// <summary>
    /// Sends a request to the LLM provider after enforcing token rate limit and concurrency.
    /// </summary>
    /// <param name="estimatedTokens">Estimated input tokens for this request.</param>
    /// <param name="sendAsync">A delegate that sends the actual HTTP request.</param>
    /// <param name="cancellationToken">A cancellation token to cancel the operation.</param>
    /// <returns>The response from the LLM provider.</returns>
    /// <remarks>
    /// Child classes should call this helper to enforce global limits. A call waits for room in the
    /// token window before it takes a concurrency slot, so a slot is held only while a call sends and
    /// receives, never while it waits for tokens.
    /// </remarks>
    protected async Task<ResponseContentSequence> SendRequestWithGuardsAsync(
        int estimatedTokens,
        Func<Task<ResponseContentSequence>> sendAsync,
        CancellationToken cancellationToken = default)
    {
        TokenReservation reservation = await TokenRateLimiter.WaitForPermissionAsync(estimatedTokens, cancellationToken);

        try
        {
            await ConcurrencySemaphore.WaitAsync(cancellationToken);
        }
        catch
        {
            TokenRateLimiter.ReleaseUnsent(reservation);
            throw;
        }

        try
        {
            TokenRateLimiter.RecordSent(reservation);
            return await sendAsync();
        }
        finally
        {
            _ = ConcurrencySemaphore.Release();
        }
    }
}
