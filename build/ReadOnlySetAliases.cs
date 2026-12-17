// Compiled into every project by Directory.Build.props.
//
// IMigrationRecordStore's IntersectWith* methods return IReadOnlySet<T>, as they did
// in 4.0. The netstandard2.1 build has no IReadOnlySet<T>, so there, and only there,
// they return IReadOnlyCollection<T>. These aliases let one source line declare both.
//
// The condition is NET10_0_OR_GREATER rather than "not netstandard" on purpose: the
// net8.0 builds of the Aerospike, Couchbase and Postgres providers (and a net8.0 test
// run) compile against Hyperbee.Migrations' netstandard2.1 build, because core ships
// no net8.0 build. The alias each project sees must match the core build it binds to.
// Implementations should return a HashSet<T> either way: the runner calls Contains,
// and Enumerable.Contains is O(1) only on an ICollection<T>.
#if NET10_0_OR_GREATER
global using ReadOnlyIdSet = System.Collections.Generic.IReadOnlySet<string>;
global using ReadOnlyVersionSet = System.Collections.Generic.IReadOnlySet<long>;
#else
global using ReadOnlyIdSet = System.Collections.Generic.IReadOnlyCollection<string>;
global using ReadOnlyVersionSet = System.Collections.Generic.IReadOnlyCollection<long>;
#endif
