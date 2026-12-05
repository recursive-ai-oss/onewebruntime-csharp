using System;
using System.Reflection;
using RecursiveAI.OneWebRuntime.Assets;

// Reads back what the build embedded: the files and the import map a host serves through its resolver.
using EmbeddedAssetArchive archive = EmbeddedAssetArchive.FromAssembly(Assembly.GetExecutingAssembly());
Console.WriteLine("base path: " + archive.BasePath);
Console.WriteLine("files: " + archive.Count);
Console.WriteLine("import map bytes: " + archive.ImportMapJson.Length);
return archive.TryGet("/_npm/lit@3.3.3/index.js", out _) ? 0 : 1;
