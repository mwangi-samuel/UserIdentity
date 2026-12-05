using Microsoft.AspNetCore.Identity;
using UserIdentity.Application.Core.Users.Shared;
using UserIdentity.Common.Identity;

namespace UserIdentity.Application.Core.TwoFactor.Shared;

public static class TwoFactorCredentials
{
    public static async Task RemoveAuthenticatorKeyAsync(UserManager<IdentityUser> userManager, IdentityUser user)
    {
        var removeKeyResult = await userManager.RemoveAuthenticationTokenAsync(
            user,
            UserTokenNames.InternalLoginProvider,
            UserTokenNames.AuthenticatorKey
        );

        IdentityResults.EnsureSucceeded(removeKeyResult);
    }

    public static async Task RemoveAsync(UserManager<IdentityUser> userManager, IdentityUser user)
    {
        await RemoveAuthenticatorKeyAsync(userManager, user);

        var removeRecoveryCodesResult = await userManager.RemoveAuthenticationTokenAsync(
            user,
            UserTokenNames.InternalLoginProvider,
            UserTokenNames.RecoveryCodes
        );
        IdentityResults.EnsureSucceeded(removeRecoveryCodesResult);

        var disableResult = await userManager.SetTwoFactorEnabledAsync(user, false);
        IdentityResults.EnsureSucceeded(disableResult);
    }
}
