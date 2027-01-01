// The usual entry point is dev.cs at the root (dotnet dev.cs …). This one is for running it with dotnet run --project dev/tools/DevCli -- ….
return await RealtimeDebugger.DevCli.Entry.RunAsync(args);
