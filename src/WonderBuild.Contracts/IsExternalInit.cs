// Records and init-only properties need this type, which netstandard2.0 does not ship; the compiler only looks for it.
namespace System.Runtime.CompilerServices;

internal static class IsExternalInit;
