using Hyperbee.Migrations.Providers.SqlServer;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.SqlServer.Samples.Migrations;

// A code migration opens its own connection, so its work commits separately from the
// ledger row. Each insert checks for its row first, which makes a second run harmless.
[Migration( 3000 )]
[DataMigration]
public class SeedData( SqlServerConnectionFactory connections, ILogger<SeedData> logger ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        await using var connection = await connections.OpenConnectionAsync( cancellationToken );

        await AddUserAsync( connection, "Admin User", "admin@example.com", "admin", cancellationToken );
        await AddUserAsync( connection, "John Doe", "john@example.com", "user", cancellationToken );

        await AddProductAsync( connection, "Widget", "hardware", 29.99m, cancellationToken );
        await AddProductAsync( connection, "Gadget", "electronics", 49.99m, cancellationToken );

        logger.LogInformation( "Seeded users and products" );
    }

    private static async Task AddUserAsync( SqlConnection connection, string name, string email, string role, CancellationToken cancellationToken )
    {
        await using var command = new SqlCommand(
            """
            INSERT INTO sample.users (name, email, active, role, created_date)
            SELECT @name, @email, 1, @role, SYSDATETIMEOFFSET()
            WHERE NOT EXISTS (SELECT 1 FROM sample.users WHERE email = @email)
            """,
            connection );

        command.Parameters.AddWithValue( "@name", name );
        command.Parameters.AddWithValue( "@email", email );
        command.Parameters.AddWithValue( "@role", role );
        await command.ExecuteNonQueryAsync( cancellationToken );
    }

    private static async Task AddProductAsync( SqlConnection connection, string name, string category, decimal price, CancellationToken cancellationToken )
    {
        await using var command = new SqlCommand(
            """
            INSERT INTO sample.products (name, category, price, active, created_date)
            SELECT @name, @category, @price, 1, SYSDATETIMEOFFSET()
            WHERE NOT EXISTS (SELECT 1 FROM sample.products WHERE name = @name)
            """,
            connection );

        command.Parameters.AddWithValue( "@name", name );
        command.Parameters.AddWithValue( "@category", category );
        command.Parameters.AddWithValue( "@price", price );
        await command.ExecuteNonQueryAsync( cancellationToken );
    }
}
