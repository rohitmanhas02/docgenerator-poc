using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using System.Diagnostics;
using WebUI_Client.Models;
using WebUI_Client.Models.DTOs;
using WebUI_Client.Service;

namespace WebUI_Client.Controllers
{
    [Authorize] // require login for UI pages - adjust if some views should be anonymous
    public class HomeController : Controller
    {
        private readonly IWorkProxyService _workService;
        private readonly ILogger<HomeController> _logger;

        public HomeController(IWorkProxyService workService, ILogger<HomeController> logger)
        {
            _workService = workService;
            _logger = logger;
        }

        // List all items - index page       
        [Authorize]
        public async Task<IActionResult> Index()
        {
            try
            {
                // If not signed-in, trigger OIDC sign-in
                if (!User.Identity?.IsAuthenticated ?? true)
                {
                    // optional: set redirect back to Index after login
                    var props = new AuthenticationProperties { RedirectUri = Url.Action("Index") };
                    return Challenge(props, OpenIdConnectDefaults.AuthenticationScheme);
                }


                var items = await _workService.GetAllAsync();
                return View(items);
            }
            catch (InvalidOperationException invEx)
            {
                // User-friendly message: show it in UI
                _logger.LogWarning(invEx, "User-facing error while calling ConsumerAPI/WorkAPI.");
                ViewBag.UserError = invEx.Message; // display in view
                return View("Error"); // a view you can create to present friendly errors
            }
            catch (ServiceUnavailableException)
            {
                _logger.LogWarning("Consumer service unavailable - show friendly message.");
                TempData["UserMessage"] = "The backend service is temporarily unavailable. Please try again in a few minutes.";
                return View(Array.Empty<WorkItemDto>()); // show empty list with message
            }
            catch (Exception ex)
            {
                // Unexpected server error
                _logger.LogError(ex, "Unhandled error while retrieving work items.");
                return StatusCode(500, "An unexpected error occurred. Please try again later.");
            }
        }

        [Authorize]
        public async Task<IActionResult> HighPriority()
        {
            try
            {
                var items = await _workService.GetHighPriorityAsync();
                return View(items);
            }
            catch (ServiceUnavailableException ex)
            {
                _logger.LogWarning(ex, "Consumer service unavailable when loading HighPriority.");
                TempData["UserError"] = "The backend service is temporarily unavailable — please try again in a few moments.";
                return View(Array.Empty<WorkItemDto>());
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error loading HighPriority");
                TempData["UserError"] = "An unexpected error occurred. Please contact support.";
                return View(Array.Empty<WorkItemDto>());
            }
        }

        [Authorize]
        public async Task<IActionResult> Details(int id)
        {
            try
            {
                var item = await _workService.GetByIdAsync(id);
                if (item == null) return NotFound();
                return View(item);
            }
            catch (ServiceUnavailableException ex)
            {
                _logger.LogWarning(ex, "Consumer service unavailable when loading Details {Id}.", id);
                TempData["UserError"] = "The backend service is temporarily unavailable — please try again in a few moments.";
                return RedirectToAction(nameof(Index));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error loading Details {Id}.", id);
                TempData["UserError"] = "An unexpected error occurred. Please contact support.";
                return RedirectToAction(nameof(Index));
            }
        }

        // GET: Create page
        public IActionResult Create() => View();

        // POST: create new item via Consumer API
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(WorkItemDto dto)
        {
            if (!ModelState.IsValid) return View(dto);

            try
            {
                var created = await _workService.CreateAsync(dto);
                TempData["Success"] = "Work item created successfully.";
                return RedirectToAction(nameof(Details), new { id = created!.Id });
            }
            catch (ServiceUnavailableException ex)
            {
                _logger.LogWarning(ex, "Consumer service unavailable when creating WorkItem.");
                TempData["UserError"] = "Unable to save at the moment; please try again shortly.";
                return View(dto);
            }
            catch (UnauthorizedAccessException)
            {
                return Challenge();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error creating WorkItem.");
                TempData["UserError"] = "An unexpected error occurred. Please contact support.";
                return View(dto);
            }
        }

        [Authorize]
        public IActionResult Error()
        {
            // 1) If a model was provided explicitly via View("Error", model) the framework will
            //    NOT call this parameterless action. But when UseExceptionHandler redirects to
            //    /Home/Error it will call this method (no model).
            //
            // 2) Read any message put into TempData by other controllers (optional).
            // 3) If the exception handler invoked us, inspect the exception to make a user-friendly message.

            // Try any TempData-provided message first (controller code can set TempData["UserMessage"])
            var userMessage = TempData["UserMessage"] as string;

            // If no explicit message, check exception feature (UseExceptionHandler sets this)
            var exFeature = HttpContext.Features.Get<IExceptionHandlerFeature>();
            if (string.IsNullOrWhiteSpace(userMessage) && exFeature?.Error is not null)
            {
                // Choose a safe, friendly message for the UI. Never show full exception details.
                userMessage = "An unexpected error occurred. Our engineers have been notified. Please try again later.";
                // If you want different messages for common cases, inspect exFeature.Error here:
                // if (exFeature.Error is TimeoutException) userMessage = "A backend service is taking too long...";
            }

            // Build the model
            var model = new ErrorViewModel
            {
                RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier,
                UserMessage = userMessage
            };

            return View(model);
        }
    }
}

