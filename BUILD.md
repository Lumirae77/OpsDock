# Source snapshot

This is the local C# source snapshot for the tested consumer candidate, not the legacy main branch.
Use the Windows .NET SDK declared in global.json. Build and test OpsDock.sln.

ScreenBridgeReleaseInputs preserves the release's custom bridge scripts, package and lock manifests, upstream MIT notice, and inventory. The signed-off installer uses prebuilt bridge runtime files. Rebuilding the exact bridge runtime from these inputs has not yet been verified, so do not claim a reproducible build.