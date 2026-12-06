using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Faradid.Web.Authentication;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Faradid.Web.Controllers;

public sealed class AccountController : Controller
{
    private readonly ICentralAuthClient _centralAuth;
    private readonly ILogger<AccountController> _logger;
    private readonly IConfiguration? _configuration;

    public AccountController(
        ICentralAuthClient centralAuth,
        ILogger<AccountController> logger,
        IConfiguration? configuration = null)
    {
        _centralAuth = centralAuth;
        _logger = logger;
        _configuration = configuration;
    }

    [HttpGet]
    public IActionResult Login(string? returnUrl = null)
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return LocalRedirect(returnUrl ?? "/");
        }

        ViewBag.ReturnUrl = returnUrl;
        ViewBag.Config = _centralAuth.GetConfig();
        return View();
    }

    [HttpGet]
    [Route("sso/login")]
    public IActionResult SsoLogin(string? returnUrl = null)
    {
        return SsoRedirect(returnUrl);
    }

    [HttpPost]
    public IActionResult SsoRedirect(string? returnUrl = null)
    {
        var state = Guid.NewGuid().ToString("N");
        HttpContext.Session.SetString("SSO_STATE", state);
        if (!string.IsNullOrWhiteSpace(returnUrl))
        {
            HttpContext.Session.SetString("SSO_RETURN_URL", returnUrl);
        }

        var config = _centralAuth.GetConfig();
        HttpContext.Session.SetString("SSO_REDIRECT_URI", config.RedirectUri);

        var redirectUrl = _centralAuth.BuildAuthorizeUrl(state, returnUrl);
        return Redirect(redirectUrl);
    }

    [HttpGet]
    [Route("sso/callback")]
    public async Task<IActionResult> SsoCallback(string? code, string? state, string? error)
    {
        if (!string.IsNullOrWhiteSpace(error))
        {
            TempData["ErrorMessage"] = $"خطای احراز هویت متمرکز: {error}";
            return RedirectToAction(nameof(Login));
        }

        if (string.IsNullOrWhiteSpace(code))
        {
            TempData["ErrorMessage"] = "کد دسترسی از سرور هویت دریافت نشد.";
            return RedirectToAction(nameof(Login));
        }

        var savedState = HttpContext.Session.GetString("SSO_STATE");
        if (!string.IsNullOrWhiteSpace(savedState))
        {
            if (string.IsNullOrWhiteSpace(state) || !LocalAuthVerifier.ConstantTimeEquals(savedState, state))
            {
                _logger.LogWarning("Rejected SSO callback due to invalid or mismatched state parameter.");
                HttpContext.Session.Remove("SSO_STATE");
                TempData["ErrorMessage"] = "نشست احراز هویت معتبر نیست یا منقضی شده است (خطای تطابق State). لطفاً دوباره وارد شوید.";
                return RedirectToAction(nameof(Login));
            }
        }
        HttpContext.Session.Remove("SSO_STATE");

        var savedRedirectUri = HttpContext.Session.GetString("SSO_REDIRECT_URI");
        var exchange = await _centralAuth.ExchangeSsoCodeAsync(code, savedRedirectUri);
        if (!exchange.IsSuccess || exchange.Value == null)
        {
            TempData["ErrorMessage"] = exchange.ErrorMessage ?? "تبادل اطلاعات با سرور هویت متمرکز با شکست مواجه شد.";
            return RedirectToAction(nameof(Login));
        }

        var user = exchange.Value.User;
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id),
            new(ClaimTypes.Name, user.FullName ?? user.Username),
            new(ClaimTypes.Email, user.Email ?? string.Empty),
            new("Username", user.Username)
        };

        if (user.Roles != null)
        {
            foreach (var r in user.Roles)
            {
                claims.Add(new(ClaimTypes.Role, r));
            }
        }

        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity);

        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal);

        var returnUrl = HttpContext.Session.GetString("SSO_RETURN_URL");
        HttpContext.Session.Remove("SSO_RETURN_URL");
        HttpContext.Session.Remove("SSO_STATE");

        return LocalRedirect(!string.IsNullOrWhiteSpace(returnUrl) ? returnUrl : "/");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DirectLogin(string username, string? password, string? returnUrl = null)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
        {
            TempData["ErrorMessage"] = "نام کاربری و رمز عبور هر دو الزامی هستند.";
            return RedirectToAction(nameof(Login), new { returnUrl });
        }

        username = username.Trim();
        password = password.Trim();

        var localAuth = _configuration?.GetSection("LocalAuth").Get<LocalAuthOptions>() ?? new LocalAuthOptions();
        if (!localAuth.AllowDirectLogin)
        {
            TempData["ErrorMessage"] = "ورود با رمز محلی غیرفعال است. لطفاً از درگاه احراز هویت مرکزی سهند (Irres Gate) استفاده نمایید.";
            return RedirectToAction(nameof(Login), new { returnUrl });
        }

        var matchedUser = localAuth.Users.FirstOrDefault(u =>
            u.Username.Equals(username, StringComparison.OrdinalIgnoreCase) ||
            (u.Aliases != null && u.Aliases.Any(a => a.Equals(username, StringComparison.OrdinalIgnoreCase))));

        if (matchedUser == null || !LocalAuthVerifier.VerifyPassword(matchedUser, password))
        {
            _logger.LogWarning("Failed direct login attempt for username {Username}.", username);
            TempData["ErrorMessage"] = "نام کاربری یا رمز عبور نامعتبر است.";
            return RedirectToAction(nameof(Login), new { returnUrl });
        }

        var resolvedUsername = matchedUser.Username;
        var displayName = string.IsNullOrWhiteSpace(matchedUser.DisplayName) ? resolvedUsername : matchedUser.DisplayName;
        var email = string.IsNullOrWhiteSpace(matchedUser.Email) ? $"{resolvedUsername}@irres.ir" : matchedUser.Email;
        var assignedRole = string.IsNullOrWhiteSpace(matchedUser.Role) ? "Client" : matchedUser.Role;

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, resolvedUsername),
            new(ClaimTypes.Name, displayName),
            new(ClaimTypes.Email, email),
            new(ClaimTypes.Role, assignedRole),
            new("Username", resolvedUsername)
        };

        if (assignedRole.Equals("Admin", StringComparison.OrdinalIgnoreCase))
        {
            claims.Add(new(ClaimTypes.Role, "SeoSpecialist"));
        }

        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));

        TempData["SuccessMessage"] = $"خوش آمدید، {displayName}. وارد سامانه فَرادید شدید.";
        return LocalRedirect(!string.IsNullOrWhiteSpace(returnUrl) ? returnUrl : "/");
    }

    [HttpPost]
    public IActionResult DevBypassLogin()
    {
        return Forbid();
    }

    [HttpPost]
    [HttpGet]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        TempData["SuccessMessage"] = "با موفقیت از سامانه فَرادید خارج شدید.";
        return RedirectToAction(nameof(Login));
    }
}
