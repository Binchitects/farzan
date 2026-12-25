// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Security.Claims;
using Llm.Core.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Llm.Api.Identity;

/// <summary>
/// Stamps the time of the real sign-in into the session, and carries it over
/// when the session is refreshed (password change, 2FA changes). Otherwise any
/// refresh would restart the 12-hour cap, and a stolen session could be kept
/// alive forever by repeating a refreshing action.
/// </summary>
public sealed class AppSignInManager(
    UserManager<AppUser> userManager,
    IHttpContextAccessor contextAccessor,
    IUserClaimsPrincipalFactory<AppUser> claimsFactory,
    IOptions<IdentityOptions> optionsAccessor,
    ILogger<SignInManager<AppUser>> logger,
    IAuthenticationSchemeProvider schemes,
    IUserConfirmation<AppUser> confirmation)
    : SignInManager<AppUser>(userManager, contextAccessor, claimsFactory, optionsAccessor, logger, schemes, confirmation)
{
    private string? _carriedAuthTime;
    private string? _carriedSession;

    public override async Task RefreshSignInAsync(AppUser user)
    {
        _carriedAuthTime = Context.User.FindFirstValue(AppClaimsFactory.AuthTime);
        _carriedSession = Context.User.FindFirstValue(UserSessions.Claim);
        try
        {
            await base.RefreshSignInAsync(user);
        }
        finally
        {
            _carriedAuthTime = null;
            _carriedSession = null;
        }
    }

    public override async Task SignInWithClaimsAsync(AppUser user, AuthenticationProperties? authenticationProperties, IEnumerable<Claim> additionalClaims)
    {
        var at = _carriedAuthTime ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        // A real sign-in starts a session record; a refresh keeps the one it has.
        var session = _carriedSession ?? (await Context.RequestServices.GetRequiredService<UserSessions>()
            .StartAsync(user, authenticationProperties?.IsPersistent == true)).ToString();
        await base.SignInWithClaimsAsync(user, authenticationProperties, additionalClaims.Append(new Claim(AppClaimsFactory.AuthTime, at)).Append(new Claim(UserSessions.Claim, session)));
    }
}
