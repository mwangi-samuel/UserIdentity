using Microsoft.AspNetCore.Identity;

namespace UserIdentity.Application.Core.Users.Shared;

public static class UserEmailUpdate
{
    public static async Task ApplyAsync(UserManager<IdentityUser> userManager, IdentityUser user, string newEmail, bool confirmed)
    {
        var userNameFollowsEmail = string.Equals(user.UserName, user.Email, StringComparison.OrdinalIgnoreCase);

        var setEmailResult = await userManager.SetEmailAsync(user, newEmail);
        IdentityResults.EnsureSucceeded(setEmailResult);

        if (confirmed)
        {
            user.EmailConfirmed = true;
            var updateResult = await userManager.UpdateAsync(user);
            IdentityResults.EnsureSucceeded(updateResult);
        }

        if (userNameFollowsEmail)
        {
            var setUserNameResult = await userManager.SetUserNameAsync(user, newEmail);
            IdentityResults.EnsureSucceeded(setUserNameResult);
        }
    }
}
