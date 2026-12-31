using Cassandra;
using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.Cassandra.Samples.Migrations;

// An insert replaces the row with the same key, which makes a second run harmless.
[Migration( 3000 )]
[DataMigration]
public class SeedData( ISession session, ILogger<SeedData> logger ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        await AddUserAsync( 1, "Admin User", "admin@example.com" );
        await AddUserAsync( 2, "John Doe", "john@example.com" );

        await AddProductAsync( "hardware", "Widget", 29.99m );
        await AddProductAsync( "electronics", "Gadget", 49.99m );

        logger.LogInformation( "Seeded users and products" );
    }

    private Task AddUserAsync( int id, string name, string email ) =>
        session.ExecuteAsync( new SimpleStatement( "INSERT INTO sample.users (id, name, email) VALUES (?, ?, ?)", id, name, email ) );

    private Task AddProductAsync( string category, string name, decimal price ) =>
        session.ExecuteAsync( new SimpleStatement( "INSERT INTO sample.products (category, name, price) VALUES (?, ?, ?)", category, name, price ) );
}
