# Contributing to Vaani

Thanks for helping. Short rules:

1. **Open an issue first** for anything bigger than a small fix, so we agree on the approach.
2. **Build and test** before a pull request:
   ```
   dotnet build Vaani.sln -c Debug
   dotnet test src/VAANI.Tests/VAANI.Tests.csproj
   ```
3. **Tests are required.** A fix needs a test that fails without it. A rule that matches words needs a test with the same
   request in different words, because Vaani must understand meaning, not keywords.
4. **No secrets, no personal data** in code, tests, logs or fixtures. Keys live in the Windows DPAPI store only.
5. **Honest failures.** No stubs or silent fallbacks: if something cannot work, the code says so in a typed result.
6. Keep pull requests focused; describe what you changed and how you proved it.

By contributing you agree that your contribution is licensed under the MIT License of this repository.
