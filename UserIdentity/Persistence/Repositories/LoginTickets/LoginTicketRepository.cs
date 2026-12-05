using Microsoft.EntityFrameworkCore;
using PolyzenKit.Persistence.Repositories;
using UserIdentity.Domain.LoginTickets;

namespace UserIdentity.Persistence.Repositories.LoginTickets;

public class LoginTicketRepository(AppDbContext dbContext) : EntityRepository<LoginTicketEntity, Guid>(dbContext), ILoginTicketRepository
{
    public async Task<LoginTicketEntity?> GetEntityByAlternateIdAsync(
        LoginTicketEntity entity,
        QueryCondition queryCondition,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(entity.Ticket);

        var existingEntity = await DbSet.SingleOrDefaultAsync(e => e.Ticket == entity.Ticket && e.AppId == entity.AppId, cancellationToken);

        return queryCondition.Apply(existingEntity, entity.Ticket);
    }

    public async Task DeleteEntityItemsAsync(string userId, CancellationToken cancellationToken = default) =>
        await DbSet.Where(e => e.UserId == userId).ExecuteDeleteAsync(cancellationToken);

    public async Task<int> DeleteEntityItemsExpiredBeforeAsync(
        DateTime expiredBefore,
        int count,
        CancellationToken cancellationToken = default
    ) => await DbSet.Where(e => e.Expires <= expiredBefore).OrderBy(e => e.Expires).Take(count).ExecuteDeleteAsync(cancellationToken);
}
