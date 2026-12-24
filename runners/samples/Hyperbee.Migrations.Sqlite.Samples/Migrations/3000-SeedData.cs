using Hyperbee.Migrations.Providers.Sqlite;
using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.Sqlite.Samples.Migrations;

[Migration( 3000 )]
[DataMigration]
public class SeedData( SqliteConnectionFactory connections, ILogger<SeedData> logger ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        // code migration: seed data using the injected SqliteConnectionFactory.
        //
        // This connection commits separately from the ledger row, so the work has to be
        // safe to repeat. Fixed keys plus ON CONFLICT DO NOTHING make it so.

        logger.LogInformation( "Seeding data via code migration" );

        await using var connection = await connections.OpenConnectionAsync( cancellationToken );
        await using var transaction = connection.BeginTransaction();

        await using ( var command = connection.CreateCommand() )
        {
            command.Transaction = transaction;
            command.CommandText =
                """
                INSERT INTO users (user_id, name, email, active, role, created_date)
                VALUES (@id, @name, @email, @active, @role, @created)
                ON CONFLICT DO NOTHING
                """;

            foreach ( var (id, name, email, role, created) in new[]
            {
                (1, "Admin User", "admin@example.com", "admin", "2024-01-01T00:00:00Z"),
                (2, "John Doe", "john@example.com", "user", "2024-01-15T10:30:00Z")
            } )
            {
                command.Parameters.Clear();
                command.Parameters.AddWithValue( "@id", id );
                command.Parameters.AddWithValue( "@name", name );
                command.Parameters.AddWithValue( "@email", email );
                command.Parameters.AddWithValue( "@active", true );
                command.Parameters.AddWithValue( "@role", role );
                command.Parameters.AddWithValue( "@created", created );
                await command.ExecuteNonQueryAsync( cancellationToken );
            }
        }

        logger.LogInformation( "Seeded users" );

        await using ( var command = connection.CreateCommand() )
        {
            command.Transaction = transaction;
            command.CommandText =
                """
                INSERT INTO products (product_id, name, category, price, active, created_date)
                VALUES (@id, @name, @category, @price, @active, @created)
                ON CONFLICT DO NOTHING
                """;

            foreach ( var (id, name, category, price, created) in new[]
            {
                (1, "Widget", "hardware", 29.99, "2024-03-01T08:00:00Z"),
                (2, "Gadget", "electronics", 49.99, "2024-03-15T12:00:00Z")
            } )
            {
                command.Parameters.Clear();
                command.Parameters.AddWithValue( "@id", id );
                command.Parameters.AddWithValue( "@name", name );
                command.Parameters.AddWithValue( "@category", category );
                command.Parameters.AddWithValue( "@price", price );
                command.Parameters.AddWithValue( "@active", true );
                command.Parameters.AddWithValue( "@created", created );
                await command.ExecuteNonQueryAsync( cancellationToken );
            }
        }

        logger.LogInformation( "Seeded products" );

        await transaction.CommitAsync( cancellationToken );

        logger.LogInformation( "Seed data migration completed" );
    }
}
