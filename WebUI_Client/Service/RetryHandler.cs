namespace WebUI_Client.Service
{
    /// <summary>
    /// Simple retry DelegatingHandler with exponential backoff for transient HTTP errors.
    /// This avoids Polly and keeps a simple lightweight retry implementation.
    /// Retries on HttpRequestException and 5xx responses.
    /// </summary>
    public class RetryHandler : DelegatingHandler
    {
        private readonly int _maxRetries;
        private readonly TimeSpan _initialDelay;

        public RetryHandler(int maxRetries = 3, TimeSpan? initialDelay = null)
        {
            _maxRetries = Math.Max(1, maxRetries);
            _initialDelay = initialDelay ?? TimeSpan.FromSeconds(1);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            int attempt = 0;
            Exception? lastException = null;

            while (true)
            {
                attempt++;
                try
                {
                    var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

                    // If server error (5xx) consider retrying
                    if ((int)response.StatusCode >= 500 && attempt <= _maxRetries)
                    {
                        // dispose and retry
                        response.Dispose();

                        // compute exponential backoff: initialDelay * 2^(attempt-1)
                        var multiplier = Math.Pow(2, attempt - 1);
                        var delayMs = multiplier * _initialDelay.TotalMilliseconds;
                        var delay = TimeSpan.FromMilliseconds(delayMs);

                        await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    return response;
                }
                catch (HttpRequestException ex) when (attempt <= _maxRetries)
                {
                    lastException = ex;

                    var multiplier = Math.Pow(2, attempt - 1);
                    var delayMs = multiplier * _initialDelay.TotalMilliseconds;
                    var delay = TimeSpan.FromMilliseconds(delayMs);

                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                    continue;
                }
            }
        }
    }
}
