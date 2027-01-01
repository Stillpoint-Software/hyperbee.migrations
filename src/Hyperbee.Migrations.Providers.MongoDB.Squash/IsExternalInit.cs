// Compiled only into the netstandard2.1 build. Testcontainers brings in a Docker.DotNet
// assembly whose netstandard2.1 build has a public IsExternalInit, so PolySharp does not
// generate one here, and our init accessors would refer to that assembly. Its net8.0 build
// lacks the type, so a net8.0 project could not use those accessors (CS7069).

namespace System.Runtime.CompilerServices;

internal static class IsExternalInit;
