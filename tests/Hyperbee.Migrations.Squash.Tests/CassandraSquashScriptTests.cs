using FluentAssertions;
using Hyperbee.Migrations.Providers.Cassandra.Parsers;
using Hyperbee.Migrations.Providers.Cassandra.Squash;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Squash.Tests;

// The statements are written the way a server describes its schema.
[TestClass]
public class CassandraSquashScriptTests
{
    private const string Users = "CREATE TABLE shop.users (\n    id int,\n    seq int,\n    name text,\n    PRIMARY KEY (id, seq)\n) WITH CLUSTERING ORDER BY (seq ASC)\n    AND comment = ''\n    AND gc_grace_seconds = 864000;";

    private static readonly IReadOnlyDictionary<string, string> Defaults = CqlObject.ParseOptions(
        "CREATE TABLE p.t (\n    id int PRIMARY KEY\n) WITH comment = ''\n    AND gc_grace_seconds = 864000", out _ );

    [TestMethod]
    public void Options_with_the_default_value_are_left_out()
    {
        Difference( [], [Users] ).Should().Be( Users.Replace( "\n    AND comment = ''\n    AND gc_grace_seconds = 864000", "" ) );
        Difference( [Users], [Users] ).Should().BeEmpty();
    }

    [TestMethod]
    [DataRow( "comment = ''", "comment = 'a AND gc = 1'", "ALTER TABLE shop.users WITH comment = 'a AND gc = 1';" )]
    [DataRow( "name text", "name text,\n    \"Full Name\" map<text, int> static", "ALTER TABLE shop.users ADD \"Full Name\" map<text, int> static;" )]
    [DataRow( "    name text,\n", "", "ALTER TABLE shop.users DROP name;" )]
    public void A_table_is_changed_in_place_and_back( string from, string to, string statement )
    {
        var changed = Users.Replace( from, to );

        Difference( [Users], [changed] ).Should().Be( statement );
        Difference( [changed], [Users] ).Should().StartWith( "ALTER TABLE shop.users " );
    }

    [TestMethod]
    [DataRow( "PRIMARY KEY (id, seq)", "PRIMARY KEY ((id, seq))", "the primary key" )]
    [DataRow( "seq ASC", "seq DESC", "the clustering order" )]
    [DataRow( "name text", "name blob", "the column `name` from `text` to `blob`" )]
    public void A_change_that_needs_a_new_table_is_refused( string from, string to, string what )
    {
        var act = () => Difference( [Users], [Users.Replace( from, to )] );

        act.Should().Throw<MigrationException>().WithMessage( $"*{what} of the table `shop.users`*" );
    }

    [TestMethod]
    public void A_type_can_only_get_more_fields()
    {
        const string before = "CREATE TYPE shop.address (\n    street text,\n    zip int\n);";

        Difference( [before], [before.Replace( "zip int", "zip int,\n    city text" )] ).Should().Be( "ALTER TYPE shop.address ADD city text;" );

        var act = () => Difference( [before], [before.Replace( "street", "road" )] );
        act.Should().Throw<MigrationException>().WithMessage( "*the type `shop.address`*" );
    }

    [TestMethod]
    public void A_keyspace_is_altered() =>
        Difference( ["CREATE KEYSPACE shop WITH replication = {'dc': '1'};"], ["CREATE KEYSPACE shop WITH replication = {'dc': '3'};"] )
            .Should().Be( "ALTER KEYSPACE shop WITH replication = {'dc': '3'};" );

    [TestMethod]
    public void The_script_reader_finds_each_statement_of_a_squash()
    {
        string[] schema =
        [
            Users.Replace( "comment = ''", "comment = 'it''s; -- one'" ),
            "CREATE FUNCTION shop.f(a int)\n    CALLED ON NULL INPUT\n    RETURNS int\n    LANGUAGE java\n    AS $$ int b = a; /* ' */ return b; $$;",
            "CREATE TABLE shop.\"a;b\" (\n    id int PRIMARY KEY\n) WITH comment = '';"
        ];

        CqlScript.Split( Difference( [], schema ) ).Should().HaveCount( schema.Length );
    }

    [TestMethod]
    public void What_a_squash_cannot_carry_is_refused()
    {
        var act = () => Difference( [], ["CREATE TRIGGER t ON shop.users USING 'x';"] );

        act.Should().Throw<MigrationException>().WithMessage( "*CREATE TRIGGER*" );
    }

    private static string Difference( string[] before, string[] after ) =>
        CassandraSquashScript.Difference( Snapshot( before ), Snapshot( after ) );

    private static CassandraSnapshot Snapshot( string[] statements ) =>
        new( statements.Select( statement => CqlObject.Parse( "shop", "", statement, Defaults ) ).ToArray(), Defaults, new Dictionary<string, long>() );
}
