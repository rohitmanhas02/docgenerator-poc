using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Identity.Web;
using Microsoft.Identity.Web.UI;
using System.Net.Http.Headers;
using WebUI_Client.Service;

var builder = WebApplication.CreateBuilder(args);

// ─────────────────────────────────────────────────────────────-
// 1. Add MVC + Razor Pages with Microsoft Identity UI integration
//    - AddControllersWithViews: enables MVC controllers + views.
//    - AddRazorPages: enables Razor Pages.
//    - AddMicrosoftIdentityUI: injects built-in UI for login/logout/error pages.
// ─────────────────────────────────────────────────────────────
builder.Services.AddControllersWithViews().AddMicrosoftIdentityUI();
builder.Services.AddRazorPages().AddMicrosoftIdentityUI();

// ─────────────────────────────────────────────────────────────
// 2. Configure Authentication with Azure AD (OIDC interactive login)
//    - Reads AzureAd section from appsettings.json for authority, clientId, etc.
//    - Acquires tokens for downstream API calls using configured scope.
//    - Adds in-memory token caching to avoid re-authenticating repeatedly.
// ─────────────────────────────────────────────────────────────
var consumerScope = builder.Configuration["ConsumerApi:Scope"]
    ?? throw new InvalidOperationException("ConsumerApi:Scope not configured in appsettings.");

builder.Services.AddAuthentication(OpenIdConnectDefaults.AuthenticationScheme)
    .AddMicrosoftIdentityWebApp(builder.Configuration.GetSection("AzureAd"))
    .EnableTokenAcquisitionToCallDownstreamApi(new[] { builder.Configuration["ConsumerApi:Scope"] })
    .AddInMemoryTokenCaches();

// ─────────────────────────────────────────────────────────────
// 3. Register IHttpContextAccessor
//    - Makes HttpContext available to services (e.g., for inspecting user claims).
// ─────────────────────────────────────────────────────────────
builder.Services.AddHttpContextAccessor();

// ─────────────────────────────────────────────────────────────
// 4. Configure Authorization
//    - Enables policy/role-based authorization (policies can be added later).
// ─────────────────────────────────────────────────────────────
builder.Services.AddAuthorization();

// ─────────────────────────────────────────────────────────────
// 5. Register a custom DelegatingHandler (RetryHandler)
//    - This will be injected into HttpClient pipelines to retry failed requests.
// ─────────────────────────────────────────────────────────────
builder.Services.AddTransient<RetryHandler>(); // injected into pipeline

// ─────────────────────────────────────────────────────────────
// 6. Register a typed HttpClient for WorkProxyService
//    - IWorkProxyService is implemented by WorkProxyService.
//    - BaseAddress & headers configured from appsettings.json.
//    - Attaches RetryHandler for resilience.
// ─────────────────────────────────────────────────────────────
builder.Services.AddScoped<IWorkProxyService, WorkProxyService>();

builder.Services.AddHttpClient<IWorkProxyService, WorkProxyService>(client =>
{
    var baseUrl = builder.Configuration["ConsumerApi:BaseUrl"] ?? throw new InvalidOperationException("ConsumerApi:BaseUrl not set");
    client.BaseAddress = new Uri(baseUrl);
    client.Timeout = TimeSpan.FromSeconds(120);
    client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
})
.AddHttpMessageHandler<RetryHandler>();

var app = builder.Build();

// ─────────────────────────────────────────────────────────────
// 7. Configure HTTP request pipeline
//    - In production: use global exception handler & HSTS.
//    - Enable HTTPS redirection and serve static files (wwwroot).
//    - Enable routing, authentication, and authorization middlewares.
// ─────────────────────────────────────────────────────────────
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();

app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();

// ─────────────────────────────────────────────────────────────
// 8. Configure Endpoints
//    - Default MVC route: /Home/Index/{id?}.
//    - Map Razor Pages endpoints.
// ─────────────────────────────────────────────────────────────
app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.MapRazorPages();

// ─────────────────────────────────────────────────────────────
// 9. Run the application
// ─────────────────────────────────────────────────────────────
app.Run();
