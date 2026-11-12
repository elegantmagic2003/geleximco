using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Ioc.Api.Persistence;

public sealed class IocDbContextDesignFactory : IDesignTimeDbContextFactory<IocDbContext>
{
    public IocDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<IocDbContext>()
            .UseNpgsql(
                "Host=127.0.0.1;Port=5432;Database=ioc;Username=ioc;Password=ioc_dev_password",
                postgres => postgres.UseNetTopologySuite())
            .Options;
        return new IocDbContext(options);
    }
}
