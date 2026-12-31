# Contributing to SearchFlow

Thank you for helping make **SearchFlow** faster, cleaner, and more useful!

## Development Setup

1. Install Windows 10/11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download).
2. Fork and clone the repository:
   ```powershell
   git clone https://github.com/coolygoondev/SearchFlow.git
   cd SearchFlow
   ```
3. Build in Release mode:
   ```powershell
   dotnet build -c Release
   ```
4. Always run the read-only self-test before opening a PR:
   ```powershell
   .\bin\Release\net10.0-windows\SearchFlow.exe --verify=report.txt
   ```

## Guidelines

- Keep personal paths, usernames, and machine-specific app names out of source code. Put local overrides in `%LOCALAPPDATA%\SearchFlow\voice_hints.json`.
- Keep animations GPU/compositor-friendly and avoid stretching backdrop layers.
- Ensure `dotnet build -c Release` succeeds with **0 warnings and 0 errors**.
- Keep changes focused and describe how you tested them in your PR description.
