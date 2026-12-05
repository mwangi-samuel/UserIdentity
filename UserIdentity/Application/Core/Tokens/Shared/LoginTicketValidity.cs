using System.Diagnostics.CodeAnalysis;
using UserIdentity.Common.Enums;
using UserIdentity.Domain.LoginTickets;

namespace UserIdentity.Application.Core.Tokens.Shared;

public static class LoginTicketValidity
{
    public static bool IsUsable([NotNullWhen(true)] LoginTicketEntity? loginTicket, SignInStep step, DateTime now)
    {
        if (loginTicket is null)
            return false;

        var isForStep = loginTicket.Step == step;
        var isUnexpired = loginTicket.Expires > now;

        return isForStep && isUnexpired;
    }
}
