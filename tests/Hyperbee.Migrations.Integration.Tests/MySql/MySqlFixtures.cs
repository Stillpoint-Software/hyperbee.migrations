using Hyperbee.Migrations.Providers.MySql.Resources;

// The namespace matches the Resources folder on purpose: ResourceHelper looks a script up
// as {migration namespace}.{version}-{name}.*, which is then exactly the logical name that
// MSBuild gives Resources\{version}-{name}\*.
namespace Hyperbee.Migrations.Integration.Tests.MySql.Resources;

#if INTEGRATIONS

public static class MySqlFixture
{
    // Every fixture carries it, because other tests run each migration in this assembly
    // that has no profile.
    public const string Profile = "mysql-runner";
}

[Migration( 1000, null, null, true, MySqlFixture.Profile )]
public class CreateWidgets( MySqlResourceRunner<CreateWidgets> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) =>
        runner.AllSqlFromAsync( cancellationToken );
}

[Migration( 2000, null, null, true, MySqlFixture.Profile )]
public class SeedWidgets( MySqlResourceRunner<SeedWidgets> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) =>
        runner.SqlFromAsync( "seed.sql", TimeSpan.FromMilliseconds( 500 ), cancellationToken );

    public override Task DownAsync( CancellationToken cancellationToken = default ) =>
        runner.SqlFromAsync( "down.sql", cancellationToken );
}

[Migration( 3000, null, null, true, MySqlFixture.Profile )]
public class BrokenScript( MySqlResourceRunner<BrokenScript> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) =>
        runner.AllSqlFromAsync( cancellationToken );
}

[Migration( 4000, null, null, true, MySqlFixture.Profile )]
public class SlowScript( MySqlResourceRunner<SlowScript> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) =>
        runner.AllSqlFromAsync( TimeSpan.FromMilliseconds( 500 ), cancellationToken );
}

[Migration( 4500, null, null, true, MySqlFixture.Profile )]
public class CanceledScript( MySqlResourceRunner<CanceledScript> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) =>
        runner.AllSqlFromAsync( TimeSpan.Zero, cancellationToken );
}

[Migration( 5000, null, null, true, MySqlFixture.Profile, Replaces = new long[] { 1000, 2000 } )]
public class SquashedWidgets : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) =>
        throw new InvalidOperationException( "must not run where 1000 and 2000 are applied" );
}

[Migration( 6000, null, null, true, MySqlFixture.Profile )]
public class BrokenDataScript( MySqlResourceRunner<BrokenDataScript> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) =>
        runner.AllSqlFromAsync( cancellationToken );
}

#endif
