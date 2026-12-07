1. Fixed: `expected.txt` now has 31 separate executable expectations. Line 29 independently checks `+ DAT005 App/GuardAndElse.cs`, and the runner will print the stated `ok` entry.

2. Fixed: project properties are evaluated in the intended document order via `propsDocs.Append(doc).Concat(targetsDocs)`. Therefore `Sub/Directory.Build.targets` overrides `Inner.csproj` from `net10.0` to `net8.0`, producing `PRJ001`.

Remaining real must-fix: none for v1.4. Conditional MSBuild evaluation remains approximate, but the scanner clearly presents itself as a lead generator, so that is not a ship blocker.

Score: **9.7/10**

Final ship decision: **Yes**

The reported 31/31 result is consistent with the supplied code, though I did not execute it as requested.