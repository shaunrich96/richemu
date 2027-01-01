# source this to use the project's own .NET SDK
R="$(cd "$(dirname "${BASH_SOURCE[0]:-$0}")" && pwd)"
export DOTNET_ROOT="$R/.tools/dotnet" PATH="$R/.tools/dotnet:$R/.tools/zig:$PATH" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
export NUGET_PACKAGES="$R/.tools/nuget" DOTNET_CLI_HOME="$R/.tools/home"
