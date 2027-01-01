// Entry point for development: dotnet dev.cs <subcommand> (for the list, dotnet dev.cs --help). dev/tools/DevCli holds the steps.
#:project dev/tools/DevCli/DevCli.csproj
// The default of file-based apps (PublishAot=true) turns off reflection-based JSON serialization. Make it run the same as dotnet run --project.
#:property PublishAot=false
return await RealtimeDebugger.DevCli.Entry.RunAsync(args);
