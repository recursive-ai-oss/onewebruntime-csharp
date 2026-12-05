using Xunit;

// Module-level members of the typed proxies (a package's functions and values) reach the one script host that is installed, so the sample
// windows take turns.
[assembly: CollectionBehavior(CollectionBehavior.CollectionPerAssembly)]
