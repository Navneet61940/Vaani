# Examiner tests (independent sandbox examination, 2026-12-12/13)
- `[Trait("Examiner","Defect")]` tests FAIL on purpose while the finding is open (EXA/EXB/EXC/EXD/EXL ids, see docs/EXAMINER_REPORT.md). They turn green when the product is fixed.
- `[Trait("Examiner","Check")]` tests must always pass.
- Everyday green run:  dotnet test src/VAANI.Tests/VAANI.Tests.csproj --filter "Examiner!=Defect"
- Open-defect run:     dotnet test src/VAANI.Tests/VAANI.Tests.csproj --filter "Examiner=Defect"
- Sandbox only: temp dirs, sentinel keys, fakes. Never set VAANI_REALINPUT_TESTS from these tests.
