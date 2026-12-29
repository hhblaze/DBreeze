---
type: report
title: "DBreeze 1.150 release preparation"
description: "Local package identification, ranked search documentation, signed assembly checks and compatibility with DBreezeRust."
sources:
  - id: targets
    resource: "../../../Deployment/Deployer/Deployer/Program.cs"
  - id: manifest
    resource: "../../../Deployment/Nuspec/DBreeze.nuspec"
  - id: template
    resource: "../../../Deployment/Nuspec/DBreezePrototype.nuspec"
  - id: nu5128
    resource: "https://learn.microsoft.com/en-us/nuget/reference/errors-and-warnings/nu5128"
  - id: search
    resource: "text-bm25.md"
  - id: manual
    resource: "../../DBreeze NET. Human Documentation_hist.docx"
  - id: guide
    resource: "../DBreeze_skill.md"
  - id: benchmark
    resource: "../../benchmarks/DBreezeVsSQLite.md"
---

# DBreeze 1.150.2026.1229

Prepared locally on 29 December 2026 using the existing Deployer and NuGet tooling. The build used an isolated staging copy so the previous release package remained available. The package contains 18 strong-named assemblies with version 1.150.2026.1229. The ranked transaction API is in the net8.0 and net11.0 assets. Older targets keep their existing feature sets.

| File | SHA-256 |
|---|---|
| DBreeze.1.150.2026.1229.nupkg | `11B8CCA2E9B57FC550333A9C5A408E5F2E1BCBC4864FB29ACC87A438292C160D` |
| lib/net8.0/DBreeze.dll | `BBBEF70CEF58A911D8C430EC7C482B8185ABBA13F54A11C23FDED09AF33286E6` |
| lib/net11.0/DBreeze.dll | `D6B792C556C4E44130D9F2F6AC877CE1B25510011B07AE6D64CA2123C054826D` |

The final package passed the ZIP integrity check and packed without warnings. The adjacent .nupkg.sha256 file records the final package checksum. The Ultimate archive includes the updated PDF and application skill alongside the target ZIPs. Publication to NuGet and pushing a Git commit are separate actions.

The .NET 8 and .NET 11 Release test builds with durability hooks each emitted 303 PASS lines. The cross-engine script emitted 244 PASS lines using the packaged net8.0 DLL as the release reader. Only tests that terminate a .NET writer at an internal checkpoint used a separate instrumented assembly. The release DLLs extracted from the package also passed 21 search checks per target against the Rust library from the Windows ZIP, including 9,000 deferred changes. These checks do not constitute a runtime test of every legacy assembly.

The [usage guide](../DBreeze_skill.md#91-bm25-bm25f-and-hybrid-rrf) and the [Word manual](../../DBreeze%20NET.%20Human%20Documentation_hist.docx) contain the same worked example. The example ran on one closed-and-reopened database in .NET, Rust, Python and .NET order. All runs placed document 101 before 102. Both rank contributions and the final two-document count were checked. Existing WABI tables do not require reindexing.

Use the [current performance report](../../benchmarks/DBreezeVsSQLite.md) for ordinary disk operations. Its file name stays the same across releases.

## Framework dependency groups

The [prototype](../../../Deployment/Nuspec/DBreezePrototype.nuspec) and its generated DBreeze.nuspec declare one empty dependency group for each of the 18 library targets. This resolves [NU5128](https://learn.microsoft.com/en-us/nuget/reference/errors-and-warnings/nu5128) without suppressing package analysis. The Deployer substitutes the release version into the prototype. Maintain the groups there when adding targets or introducing package dependencies.

On 29 December 2026 the local package was repacked at the same version. NuGet changed the manifest schema from 2011/08 to 2012/06. All 18 DLLs, all 18 XML documentation files, the README, icon and license matched the previous package byte for byte. The library fingerprints used for interoperability and performance measurements are unchanged.

Two local feeds with independent caches supplied the exact package version before and after the change. PackageReference clients built for net472, netstandard2.1, net6.0, net8.0, net10.0 and net11.0. Compile and runtime asset paths in project.assets.json matched across variants. The net10.0 client selected net8.0. The other five selected their own folders. The repack check covered restore and compilation without executing the applications.
