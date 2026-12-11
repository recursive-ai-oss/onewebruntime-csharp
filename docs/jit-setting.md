# JIT setting for apps

A .NET runtime fault in the on-stack-replacement helper ([dotnet/runtime#138846](https://github.com/dotnet/runtime/issues/138846)) can be reached during long, loop-heavy script runs under tiered JIT. An app that references `RecursiveAI.OneWebRuntime` therefore gets `TieredCompilationQuickJitForLoops` set to `false` by default (the package's `buildTransitive` props file), so methods with loops are compiled fully optimized from their first call. NativeAOT apps have no JIT and are unaffected. To opt out, set the property in the project file; a value the project sets is kept:

```xml
<PropertyGroup>
  <TieredCompilationQuickJitForLoops>true</TieredCompilationQuickJitForLoops>
</PropertyGroup>
```
