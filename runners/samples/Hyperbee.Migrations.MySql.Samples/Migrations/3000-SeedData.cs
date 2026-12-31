using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace Hyperbee.Migrations.MySql.Samples.Migrations;

// Each insert checks for its row first, which makes a second run harmless.
[Migration( 3000 )]
[DataMigration]
public class SeedData( MySqlDataSource dataSource, ILogger<SeedData> logger ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        await using var connection = await dataSource.OpenConnectionAsync( cancellationToken );

        await AddUserAsync( connection, "Admin User", "admin@example.com", "admin", cancellationToken );
        await AddUserAsync( connection, "John Doe", "john@example.com", "user", cancellationToken );

        await AddProductAsync( connection, "Widget", "hardware", 29.99m, cancellationToken );
        await AddProductAsync( connection, "Gadget", "electronics", 49.99m, cancellationToken );

        logger.LogInformation( "Seeded users and products" );
    }

    private static async Task AddUserAsync( MySqlConnection connection, string name, string email, string role, CancellationToken cancellationToken )
    {
        await using var command = new MySqlCommand(
            """
            INSERT INTO users (name, email, active, role, created_date)
            SELECT @name, @email, true, @role, UTC_TIMESTAMP(6) FROM DUAL
            WHERE NOT EXISTS (SELECT 1 FROM users WHERE email = @email)
            """,
            connection );

        command.Parameters.AddWithValue( "@name", name );
        command.Parameters.AddWithValue( "@email", email );
        command.Parameters.AddWithValue( "@role", role );
        await command.ExecuteNonQueryAsync( cancellationToken );
    }

    private static async Task AddProductAsync( MySqlConnection connection, string name, string category, decimal price, CancellationToken cancellationToken )
    {
        await using var command = new MySqlCommand(
            """
            INSERT INTO products (name, category, price, active, created_date)
            SELECT @name, @category, @price, true, UTC_TIMESTAMP(6) FROM DUAL
            WHERE NOT EXISTS (SELECT 1 FROM products WHERE name = @name)
            """,
            connection );

        command.Parameters.AddWithValue( "@name", name );
        command.Parameters.AddWithValue( "@category", category );
        command.Parameters.AddWithValue( "@price", price );
        await command.ExecuteNonQueryAsync( cancellationToken );
    }
}
