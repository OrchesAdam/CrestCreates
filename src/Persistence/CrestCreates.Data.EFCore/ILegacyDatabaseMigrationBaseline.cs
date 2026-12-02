using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CrestCreates.Data.EFCore;

public interface ILegacyDatabaseMigrationBaseline
{
    Task ApplyAsync(DbContext dbContext, CancellationToken cancellationToken = default);
}
