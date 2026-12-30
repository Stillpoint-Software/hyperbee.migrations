using System.Reflection;
using FluentAssertions;
using Hyperbee.Migrations.Squash;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Squash.Tests;

[TestClass]
public class SquashSnapshotTests
{
    // Any other ToVersion would let the runner carry on past the range.
    [TestMethod]
    [DataRow( 10L, 10L )]
    [DataRow( 19L, 10L )]
    [DataRow( 25L, 20L )]
    public void StopAt_PicksTheHighestVersionInScope( long version, long expected )
    {
        var options = Options();

        SquashSnapshot.StopAt( options, version );

        options.ToVersion.Should().Be( expected );
        options.Assemblies.Should().HaveCount( 1 );
    }

    [TestMethod]
    public void StopAt_BeforeTheFirstMigration_LeavesNothingToRun()
    {
        var options = Options();

        SquashSnapshot.StopAt( options, 9 );

        options.Assemblies.Should().BeEmpty();
    }

    [TestMethod]
    public void Added_KeepsTheOrderOfTheLaterSnapshot() =>
        SquashSnapshot.Added( ["ledger", "b"], ["z", "b", "ledger", "a"] ).Should().Equal( "z", "a" );

    [TestMethod]
    public void Added_WhenSomethingIsGone_Throws()
    {
        var act = () => SquashSnapshot.Added( ["ledger", "b"], ["ledger", "b, changed"] );

        act.Should().Throw<MigrationException>().WithMessage( "*Start the range*defined by: b" );
    }

    [TestMethod]
    public void ToScript_EndsEveryStatement()
    {
        SquashSnapshot.ToScript( ["a", "b"] ).Should().Be( "a;\n\nb;\n" );
        SquashSnapshot.ToScript( [] ).Should().BeEmpty();
    }

    private static MigrationOptions Options() => new() { Assemblies = [new MigrationSet()], Profiles = ["squash-snapshot"] };

    private sealed class MigrationSet : Assembly
    {
        public override Type[] GetTypes() => [typeof( M10 ), typeof( M20 ), typeof( M25OtherProfile )];
    }

    [Migration( 10L, null, null, true, "squash-snapshot" )]
    public class M10 : Empty;

    [Migration( 20L, null, null, true, "squash-snapshot" )]
    public class M20 : Empty;

    [Migration( 25L, null, null, true, "squash-snapshot-other" )]
    public class M25OtherProfile : Empty;

    public abstract class Empty : Migration
    {
        public override Task UpAsync( CancellationToken cancellationToken = default ) => Task.CompletedTask;
    }
}
