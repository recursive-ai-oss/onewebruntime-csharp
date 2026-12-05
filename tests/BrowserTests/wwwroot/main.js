// Starts the .NET runtime; the program runs the tests and leaves its results in globalThis.__owrResults.
import { dotnet } from './_framework/dotnet.js';

await dotnet.create();
await dotnet.run();
