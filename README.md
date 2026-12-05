# OpsDock RC6 Complete r3

OpsDock is a Windows desktop companion to Desktop Commander. It brings app and window controls, diagnostics and the PC Remote panel together.

## Run on Windows

Extract the complete package, including the voice folder, to a directory of your choice. Run OpsDock.App.exe. Start your existing Desktop Commander connection; PC Remote is available without a second setup step. Supported actions require an authorized local connection.

Quick media actions can avoid screen capture where supported. Visual actions use a fresh, in-memory display frame and check the target and the result. The app can route routine work away from fullscreen Thorium on the primary display. App hints are local and version-specific; this release does not claim that hints speed up every command.

## Build from source

On Windows with the .NET SDK specified in global.json:

    dotnet build OpsDock.sln -c Release
    dotnet test OpsDock.sln -c Release
    dotnet publish src/OpsDock.App/OpsDock.App.csproj -c Release
    dotnet publish VoiceActions/Bridge/Bridge.csproj -c Release

Keep the published bridge files in the portable app's voice folder. The compact screen capture buffer does not write image files. Do not include local configuration, logs, screenshots or app hints when reporting issues.

Check SHA256SUMS.txt against the portable files before use.