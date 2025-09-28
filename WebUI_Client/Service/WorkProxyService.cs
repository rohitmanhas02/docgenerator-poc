using Microsoft.Identity.Client;
using Microsoft.Identity.Web;
using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Text.Json;
using WebUI_Client.Models.DTOs;
using static System.Formats.Asn1.AsnWriter;

namespace WebUI_Client.Service
{
    /// <summary>
    /// Service that calls the ConsumerAPI (WorkProxy). 
    /// - Acquires user token via ITokenAcquisition
    /// - Adds Authorization header
    /// - Returns DTOs for the UI
    /// - Provides retry / logging / graceful exceptions
    /// </summary>
    public class WorkProxyService : IWorkProxyService
    {
        private readonly HttpClient _http;
        private readonly ITokenAcquisition _tokenAcquisition;
        private readonly IConfiguration _conf;
        private readonly ILogger<WorkProxyService> _logger;
        private readonly IHttpContextAccessor _httpContextAccessor;
        private static readonly JsonSerializerOptions _jsonOptions = new() { PropertyNameCaseInsensitive = true };

        public WorkProxyService(
            HttpClient http,
            ITokenAcquisition tokenAcquisition,
            IConfiguration conf,
            ILogger<WorkProxyService> logger,
            IHttpContextAccessor httpContextAccessor)
        {
            _http = http ?? throw new ArgumentNullException(nameof(http));
            _tokenAcquisition = tokenAcquisition ?? throw new ArgumentNullException(nameof(tokenAcquisition));
            _conf = conf ?? throw new ArgumentNullException(nameof(conf));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _httpContextAccessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));
        }



        /// <summary>
        /// Ensure HTTP client has a user bearer token. If user is not signed-in or consent required,
        /// this method will throw MicrosoftIdentityWebChallengeUserException which the MS identity middleware handles
        /// (redirects user to AAD for interactive sign-in/consent).
        /// </summary>
        private async Task AddAuthHeaderForUserAsync(CancellationToken cancellationToken = default)
        {
            var scope = _conf["ConsumerApi:Scope"]
                        ?? throw new InvalidOperationException("ConsumerApi:Scope not configured in appsettings.");

            // Ensure there is a signed-in user
            var user = _httpContextAccessor?.HttpContext?.User;
            if (user?.Identity?.IsAuthenticated != true)
            {
                _logger.LogWarning("User is not signed-in. Silent token acquisition not possible.");
                // Throw a friendly exception that the UI can catch and display
                throw new InvalidOperationException("You are not signed in. Please sign in to continue.");
            }

            try
            {
                // simplest overload - Microsoft.Identity.Web will use HttpContext.User to find account/cache
                // var token = await _tokenAcquisition.GetAccessTokenForUserAsync(new[] { scope }).ConfigureAwait(false);

                //var token = await _tokenAcquisition.GetAccessTokenForAppAsync(scope);

                var scopes = new[] { scope }; // e.g. "api://<consumer-client-id>/access_as_user"
                var token = await _tokenAcquisition.GetAccessTokenForUserAsync(scopes).ConfigureAwait(false);


                if (string.IsNullOrWhiteSpace(token))
                {
                    _logger.LogWarning("GetAccessTokenForUserAsync returned empty token.");
                    throw new InvalidOperationException("Interactive sign-in required to call downstream services.");
                }

                _logger.LogInformation("raw token length={Length}", token?.Length ?? 0);

                // decode payload
                var handler = new JwtSecurityTokenHandler();
                var jwt = handler.ReadJwtToken(token);
                _logger.LogInformation("token.aud={aud}", string.Join(",", jwt.Audiences));
                _logger.LogInformation("token.scp={scp}", jwt.Claims.FirstOrDefault(c => c.Type == "scp")?.Value ?? "<none>");
                _logger.LogInformation("token.azp={azp}", jwt.Claims.FirstOrDefault(c => c.Type == "azp")?.Value ?? "<none>");
                _logger.LogInformation("token.appid={appid}", jwt.Claims.FirstOrDefault(c => c.Type == "appid")?.Value ?? "<none>");
                _logger.LogInformation("token.iss={iss}", jwt.Issuer);




                //var token = await _tokenAcquisition.GetAccessTokenForUserAsync(new[] { scope });
                _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }
            catch (MsalUiRequiredException msalEx)
            {
                // Silent token acquisition failed (interactive sign-in or consent required).
                _logger.LogInformation(msalEx, "Silent token acquisition failed for user; interactive sign-in is required.");
                // Throw a clear, user-friendly exception instead of trying to trigger MSAL UI from service layer.
                throw new InvalidOperationException("Interactive sign-in required to call downstream services. Please sign in.", msalEx);
            }
            catch (MicrosoftIdentityWebChallengeUserException webChallengeEx)
            {
                // This can occur if Microsoft.Identity.Web asked for a challenge; surface friendly error
                _logger.LogInformation(webChallengeEx, "MicrosoftIdentity.Web requested user challenge.");
                throw new InvalidOperationException("Interactive sign-in required to call downstream services. Please sign in.", webChallengeEx);
            }
            catch (Exception ex)
            {
                // Unexpected error - log details and rethrow user-facing message
                _logger.LogError(ex, "Unexpected error while acquiring token for signed in user.");
                throw new InvalidOperationException("An unexpected error occurred while acquiring credentials to call backend services. Contact support.", ex);
            }
        }


        public async Task<IEnumerable<WorkItemDto>> GetAllAsync(CancellationToken cancellationToken = default)
        {
            // Ensure HttpClient.BaseAddress is configured
            if (_http.BaseAddress == null || !_http.BaseAddress.IsAbsoluteUri)
            {
                var msg = "HttpClient.BaseAddress is not configured for WorkProxyService. Ensure ConsumerApi:BaseUrl is set in configuration.";
                _logger.LogError(msg);
                throw new InvalidOperationException(msg);
            }


            await AddAuthHeaderForUserAsync(cancellationToken);
            try
            {
                using var resp = await _http.GetAsync("api/WorkProxy", cancellationToken);
                if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                {
                    _logger.LogWarning("Unauthorized when calling ConsumerAPI.GetAll");
                    throw new UnauthorizedAccessException("Not authorized to call Consumer API");
                }

                resp.EnsureSuccessStatusCode();
                var text = await resp.Content.ReadAsStringAsync(cancellationToken);
                return JsonSerializer.Deserialize<IEnumerable<WorkItemDto>>(text, _jsonOptions) ?? Array.Empty<WorkItemDto>();
            }
            catch (HttpRequestException ex)
            {
                _logger.LogError(ex, "Network error while calling ConsumerAPI.GetAll");
                throw new ServiceUnavailableException("Unable to reach the Consumer service. Please try again later.", ex);
            }
            catch (UnauthorizedAccessException)
            {
                // bubble up; controller/UI should show friendly message or redirect to login (depending on UX)
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error while calling ConsumerAPI.GetAll");
                throw;
            }
        }

        public async Task<WorkItemDto?> GetByIdAsync(int id, CancellationToken cancellationToken = default)
        {
            await AddAuthHeaderForUserAsync(cancellationToken);
            try
            {
                using var resp = await _http.GetAsync($"api/WorkProxy/{id}", cancellationToken);
                if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
                if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                {
                    _logger.LogWarning("Unauthorized when calling ConsumerAPI.GetById {Id}", id);
                    throw new UnauthorizedAccessException("Not authorized to call Consumer API");
                }
                resp.EnsureSuccessStatusCode();
                var text = await resp.Content.ReadAsStringAsync(cancellationToken);
                return JsonSerializer.Deserialize<WorkItemDto>(text, _jsonOptions);
            }
            catch (HttpRequestException ex)
            {
                _logger.LogError(ex, "Network error while calling ConsumerAPI.GetById {Id}", id);
                throw new ServiceUnavailableException("Unable to reach the Consumer service. Please try again later.", ex);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error while calling ConsumerAPI.GetById {Id}", id);
                throw;
            }
        }

        public async Task<IEnumerable<WorkItemDto>> GetHighPriorityAsync(CancellationToken cancellationToken = default)
        {
            await AddAuthHeaderForUserAsync(cancellationToken);
            try
            {
                using var resp = await _http.GetAsync("api/WorkProxy/highpriority", cancellationToken);
                if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                {
                    _logger.LogWarning("Unauthorized when calling ConsumerAPI.GetHighPriority");
                    throw new UnauthorizedAccessException("Not authorized to call Consumer API");
                }
                resp.EnsureSuccessStatusCode();
                var text = await resp.Content.ReadAsStringAsync(cancellationToken);
                return JsonSerializer.Deserialize<IEnumerable<WorkItemDto>>(text, _jsonOptions) ?? Array.Empty<WorkItemDto>();
            }
            catch (HttpRequestException ex)
            {
                _logger.LogError(ex, "Network error while calling ConsumerAPI.GetHighPriority");
                throw new ServiceUnavailableException("Unable to reach the Consumer service. Please try again later.", ex);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error while calling ConsumerAPI.GetHighPriority");
                throw;
            }
        }

        public async Task<WorkItemDto?> CreateAsync(WorkItemDto dto, CancellationToken cancellationToken = default)
        {
            await AddAuthHeaderForUserAsync(cancellationToken);
            try
            {
                var payload = JsonSerializer.Serialize(dto);
                using var content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json");
                using var resp = await _http.PostAsync("api/WorkProxy", content, cancellationToken);

                if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                {
                    _logger.LogWarning("Unauthorized when calling ConsumerAPI.Create");
                    throw new UnauthorizedAccessException("Not authorized to call Consumer API");
                }

                resp.EnsureSuccessStatusCode();
                var text = await resp.Content.ReadAsStringAsync(cancellationToken);
                return JsonSerializer.Deserialize<WorkItemDto>(text, _jsonOptions);
            }
            catch (HttpRequestException ex)
            {
                _logger.LogError(ex, "Network error while calling ConsumerAPI.Create");
                throw new ServiceUnavailableException("Unable to reach the Consumer service. Please try again later.", ex);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error while calling ConsumerAPI.Create");
                throw;
            }
        }
    }

    // Helper custom exception to indicate the downstream service is unavailable.
    public class ServiceUnavailableException : Exception
    {
        public ServiceUnavailableException(string message, Exception? inner = null) : base(message, inner) { }
    }
}
