# Numeris testing and validation record

Consolidated on 2026-10-30 from existing local receipts. This is the single maintained test-results document. Production contracts belong in `AGENTS.md`; source code remains authoritative.

## Current evidence boundary

The cleanup started on `codex/numeris-report-fixes` with existing uncommitted AI chat, streaming, UI, test and security-wrapper changes. Earlier test runs do not certify later edits. No build, application test, live provider call, personal analytics read, credential operation or paid model evaluation was performed during consolidation.

Dates below identify historical runs. Counts are not additive: repeated suites, grouped cases and parameterized invocations overlap. A build is not a runtime pass; a screenshot is not an execution receipt. Removed receipts/images are no longer independently available. Former paths identify provenance, not live links. Preserved source snapshots, backups and Sonar reports are explicit cleanup exceptions.

The 2026-10-29 AI receipt describes the earlier five-mode panel. Its 277-pass result is not final acceptance of the subsequently changed chat/streaming implementation. Four images in `reports/ai-chat/verified/` remain visual references only; a final execution receipt tied to the current dirty chat was not established here.

## Commands and execution boundaries

Run from the repository root. These commands were not executed during cleanup.

```powershell
dotnet build Numeris.slnx -c Debug -p:Platform=x64
dotnet run --project Numeris.Tests/Numeris.Tests.csproj -c Debug -p:Platform=x64
dotnet run --project Numeris.Tests/Numeris.Tests.csproj -c Debug -p:Platform=x64 -- --ai-analysis
dotnet run --project Numeris.Tests/Numeris.Tests.csproj -c Debug -p:Platform=x64 -- --search-coverage
dotnet run --project Numeris.Tests/Numeris.Tests.csproj -c Debug -p:Platform=x64 -- --apps-reporting
dotnet run --project Numeris.Tests/Numeris.Tests.csproj -c Debug -p:Platform=x64 -- --android-export
dotnet run --project Numeris.Tests/Numeris.Tests.csproj -c Debug -p:Platform=x64 -- --ai-ui reports/ai-chat/verified
dotnet run --project Numeris.Tests/Numeris.Tests.csproj -c Debug -p:Platform=x64 -- --charts-ui
dotnet run --project Numeris.Tests/Numeris.Tests.csproj -c Debug -p:Platform=x64 -- --ui-coverage
dotnet run --project Numeris.Mcp.Tests/Numeris.Mcp.Tests.csproj -c Release --no-launch-profile
```

Both test projects use console harnesses. `dotnet test` output without executed cases is not a harness pass. The 2026-10-29 `test-test-Numeris.Tests-*.txt` and `test-test-Numeris.Mcp.Tests-*.txt` receipts contained only invocation headers, not test results.

`--apps-reporting` exercises schema upgrade, binding isolation, interrupted writes, Play import and PostHog metrics with synthetic data. The default suite includes the same cases. `--ui-coverage` opens Apps in the isolated native window and exercises the empty and cached report browser. Run `--android-export` and the MCP test project when changing the desktop schema or mobile cache boundaries.

The default Numeris harness includes source assertions and isolated native UI tests; its total is not a count of independent UI scenarios. Root-resolution tests invoke lint/security scripts with `-ResolveOnly`. Respect the current task's scanner authorization. Focused options return before the default suite. Live vault tests, Sources persistence and saved-user-data exports remain separately authorized operations. Never substitute production storage for an unavailable isolated fixture. MCP tests use synthetic storage; see `Numeris.Mcp/README.md`.

### Sonar and standard diagnostics

`sonar -PlanOnly` previews the local wrapper. The normal wrapper restores pinned .NET tools, builds Debug/x64, collects the console harness under `dotnet-coverage`, validates coverage XML and uploads analysis. It does not enable opt-in live credential tests. Build/test failure stops upload; successful upload alone does not prove the server Quality Gate passed.

Direct `tools/sonar.ps1` invocation requires process-environment `SONAR_TOKEN` and `-AllowExternalUpload`. Never put the token in this document or command transcripts. Follow current profile behavior and project authorization.

Standard outputs remain `reports/sonar.txt`, `reports/sonar-coverage.xml`, `reports/ktlint.txt`, `reports/detekt.txt`, `reports/lint.txt`, `reports/security-code.txt`, `reports/security-deps.txt` and `reports/security-secrets.txt`. Sonar directories and historical Sonar material were excluded from deletion. The console harness does not generate VSTest/TRX results.

## Latest inspected historical receipts

| Date | Recorded result | Evidence and boundary |
| --- | --- | --- |
| 2026-10-29 | Debug solution build succeeded: 0 warnings, 0 errors. | Former `reports/build-Numeris.slnx-Debug.txt`; included a missing Sonar integration-targets notice. Does not establish inclusion of all later chat edits. |
| 2026-10-29 | Chart regression log: 277 PASS lines, 0 FAIL lines. | Former `reports/charts-20261029/regression-tests.txt`. SHA-256: `11D71780D94AA41B9D4C06F15AD25CF511FAA7E08D505384DB06E5CA4300E0CD`. No new run during cleanup. |
| 2026-10-29 | Earlier OpenAI panel: reported full harness 277 PASS / 0 FAIL, focused AI checks, isolated native fixtures and final application build. | Former `reports/ai-analysis/validation.md` and `progress.md`. Final label-wrapping change was followed by native AI tests and a build, not another full harness. Superseded panel behavior; no paid semantic evaluation. |
| 2026-10-29 | Semgrep: 27 rules, 154 C# targets, 0 findings, about 97.5% parsed lines. | Retained `reports/security-code.txt`: tracked files only, three files over 1 MB skipped. Does not certify every current untracked change. |
| 2026-10-29 | NuGet audit/list: no vulnerable dependencies reported for Numeris and Numeris.Tests using configured sources. | Retained `reports/security-deps.txt`; former `dependency-vulnerable.txt` / `dependency-restore-audit.txt`. Time-specific result; separate MCP projects were outside this solution check. |
| 2026-10-29 | Gitleaks: 44 commits, no leaks reported. Lint: 0 of 242 files formatted. | Retained `reports/security-secrets.txt` and `reports/lint.txt`. History scanning/formatter output does not certify all later dirty files. |
| 2026-10-17 | Installer 1.0.3 test log: 274 PASS / 0 FAIL lines. | Former `reports/installer-verification/1.0.3/tests.log`; SHA-256 `722D4F891C3CE4D563D6C27A491F1ECCED6DEE52E4E660C4E6162A30352CD59C`. Not acceptance of 1.0.6 or 1.0.7. |
| 2026-10-16 | Search coverage: eight PASS cases covering zero-click dates, pagination boundaries/failure preservation, dimensions, weighting and atomic replacements. | Retained `reports/search-coverage-20261016/tests-after.txt`; repair data remains separate and was not reread during cleanup. |
| 2026-10-11 | PR 2 final and later app-fixes repeat logs each contain 269 PASS / 0 FAIL lines. | Former `reports/coderabbit-pr2/tests-final.txt` and `reports/app-fixes-publish/tests-repeat.txt` are byte-identical: SHA-256 `41450E2FADD5FD8EB308D8B04A71E88D9C01856381BD8EE4805B115A21874E47`. Not 538 distinct tests. |
| 2026-10-11 | MCP initial/published checks: 11 PASS / 0 FAIL; review follow-up and later app-fixes check: 14 PASS / 0 FAIL. | Former `reports/numeris-mcp/{verification,publish-verification,review-fix-verification}.txt` and `reports/app-fixes-publish/mcp-tests.txt`. Synthetic schema/filter/pagination/write-denial/stdio/WAL tests; no personal analytics. |
| 2026-10-11 | Sonar fix receipt: 43 issues corrected; final local harness 262 PASS / 0 FAIL and successful build. | Preserved `reports/sonar-issues-20261011/summary.md`. Local analyzer only; that run did not establish a new cloud Quality Gate result. |

## Historical review and runtime coverage

The following records summarize original receipts, not a new audit. A later correction does not turn an earlier failed run into a pass.

| Date / former receipt group | Outcome and material boundary |
| --- | --- |
| 2026-06-08, `INSIGHTS-IMPLEMENTATION-PLAN.md` | Insights phases marked complete; successful build/harness reported. Recorded schema was then 7. Historical claim, not the current schema or a fresh test result. |
| 2026-10-07, `reports/qa-verification.md` | Broad QA: 158 PASS / 0 FAIL, successful Debug x64 build and named native/live checks. Fixed refresh errors, busy/lifetime behavior, daily breakdown dating, weighted metrics and virtualization. Includes then-existing GA and schema 10; these retired features are not current requirements. |
| 2026-10-07, `reports/qa-analytics-removal.md` | GA removal: schema 11, unrelated tables preserved, retired-credential cleanup, 151 PASS / 0 FAIL and successful isolated/standard builds. Weighted-position mapping failure reproduced and fixed. Pre-migration DB backups retained. |
| 2026-10-07, `reports/qa-persistence-and-oauth.md` | OAuth timeout/state/denial/token validation and Bing stale state fixed. Recorded 157 ordinary checks and 162 isolated checks including five provider persistence groups. Isolated save/add/delete and data/settings preservation passed. Fresh browser-mediated Google sign-in was not established. |
| 2026-10-08, Part 1, `reports/codex-review-part-1-2026-10-08/ledger.md` | All 120 questions (001–120) accounted for. Original source/build/isolated work excluded real startup/storage/credentials/providers and owner scans. Subsequent live receipts extend only named boundaries below. |
| 2026-10-08, Part 2, `reports/review-part2-20261008/ledger.md` | All 128 questions (121–248) accounted for; build 0 warnings/errors, 90 distinct isolated regression cases passed. Initially unresolved CredentialVault read failures were corrected separately under item 156. |
| 2026-10-08, `reports/review-156-20261008/result.md` | Six targeted cases and 63 broader isolated cases passed after distinguishing missing credentials from read failures and preserving source UI state. Initial targeted run: 2 PASS / 4 FAIL; final targeted rerun passed. |
| 2026-10-08, `reports/rv156-runtime/result.md` | Actual isolated PasswordVault E_ACCESSDENIED/recovery covered seven credential types; native UI verified five provider error messages, failed-save metadata preservation and recovery. An initial null-hash helper's PASS was invalid; corrected checks supplied final evidence. No production storage acceptance inferred. |
| 2026-10-08, Part 3, `reports/codex-review-part-3/` | All 132 questions (249–380) accounted for; 11 verified problems corrected, including runtime Performance clipping. Final native harness 217 PASS / 0 FAIL and nine live readonly connection checks succeeded. Fifteen added HTTP/service tests are included in 217. Consolidates `report.md`, `cloudflare.md`, `search.md`, `performance.md`, `oauth.md` and `runtime/runtime-report.md`. |
| 2026-10-08, Part 4, `reports/review-part4-20261008/ledger.md` and `reports/review-part4-live-20261008/verification.md` | All 139 questions (381–519) accounted for; original 81 isolated invocations and static XAML checks passed. Live follow-up fixed missing-vs-zero/shared-history Insights and narrow layout clipping, and verified named refresh/inspection paths. CrUX no-field-data remained missing data, not authentication failure or invented zero. |
| 2026-10-08, Part 5, `reports/review-part5-20261008/ledger.md` | All 127 questions (520–646) accounted for; three confirmed roots corrected. Original permitted source/build/isolated work completed; runtime/distribution/owner-scan boundaries were initially unverified. Later authorized follow-up extends selected boundaries only. |
| 2026-10-08, `reports/codex-review-live-validation-2026-10-08/ledger.md` and `reports/codex-review-live-api-2026-10-08/ledger.md` | Full harness 241 PASS / 0 FAIL, actual temporary-vault test 1 PASS, native startup/saved connections. Later API checks verified stored OAuth refresh and named Google/Cloudflare/Web Analytics/Bing/CrUX/PageSpeed calls. Refresh is not fresh authorization. Legacy import changed a validation timestamp; whole connection metadata was not byte-identical. |
| 2026-10-08, `reports/authorized-validation-20261008/validation-report.md` | Build 0 warnings/errors; harness 241 PASS / 0 FAIL; lint exit 0. x64/x86 FileSystem publish/launch succeeded; ARM64 published but did not run on x64. Selected Narrator/focus/real Windows 200% text/high-contrast cases exercised. Security exit 1 on two Semgrep findings despite dependency audit passing: not a green security gate. |
| 2026-10-09, `reports/coderabbit-pr1-fixes.md` | 15 of 17 proposals fixed; two required no change after verification. Final build 0 warnings/errors, harness 252 PASS / 0 FAIL. Initial 251 PASS / 1 FAIL was a new fixture expectation, corrected before final run. Native layout/legend/list and PowerShell 5.1/7 Sonar-wrapper fixtures passed. No live APIs or production credential deletions. |
| 2026-10-11, `reports/numeris-1.0.0-release-notes.md` | Source commit `c973201847b18e4fb044c21d64eec04f32ff5b0f`, 264 passing harness checks, local installer install/start/uninstall checks on matching code. No clean Windows machine acceptance; unsigned installer. Not evidence for newer versions. |

Parts 1–5 account for 646 questions. This summary preserves scope, major dispositions and limits, not every discarded row or original prompt. No fresh 646-question review was performed.

## Remaining acceptance limits

- Current dirty chat/streaming: no final source-tied execution receipt established here. Regression sources and four verified-folder images remain.
- AI: no authorized paid semantic evaluation, independent observed model-quality pass, representative preparation latency or real generation latency recorded. Synthetic E01–E24 rubric annotations are not model performance.
- AI accessibility: the old 320-wide doubled-component-font fixture was not Windows system 200% text scale. Current chat Narrator, physical-keyboard Enter/Ctrl+Enter/Shift+Enter/Esc/Tab, scaling and reduced-motion acceptance remain separate. Older general-app checks do not transfer automatically.
- General UI: targeted historical Narrator/high-contrast/scaling checks are not exhaustive keyboard/DPI/multiple-monitor certification. Reduced-motion snapshots proved updates, not that every chart animation stopped.
- Distribution: native ARM64, Windows 10 1809, clean-machine installation, MSIX/Store signing/distribution and all upgrade paths are not established by these receipts. Published files, launch and installed-package checks remain distinct.
- Storage/credentials: isolated failures are not actual-full-disk or every production-vault failure test. Fresh interactive OAuth differs from stored-token refresh. Real-data destructive testing needs its own authorization.
- Profiling: no exhaustive native allocation/leak or production-size WAL/retention measurement established.
- Security: the 2026-10-08 exit 1 remains a historical failure. Later zero-finding receipts have their own exclusions and do not certify all current source.

## Retired plans and artifact retention

Completed core/Insights/Bing-and-Performance plans and earlier visual redesign instructions were removed from the active root. Durable contracts already live in `AGENTS.md`: WinUI, separate report pages, vault secrets, repository transactions, deterministic Insights, shared theme/chart/display formats, matte surfaces, no startup mock analytics and report-page refresh. Current source/instructions override historical proposals.

Removed `fi-en.md` concerned a knitting website's translations; `aivoiceaction-plan.md` concerned KnitTools Android. They were unrelated to Numeris, not instructions to execute here.

`UI-IMPROVEMENT-IMPLEMENTATION-PLAN.md` remains because an existing test explicitly requires it. Local-AI and OpenAI plans remain separate planning documents; cleanup does not authorize outstanding features or evaluations. The palette document remains unchanged: its non-ASCII path failed the secrets scanner, so its contents were not read. No test-framework migration, new core library, dependency/schema change or product redesign was performed.

- Maintain results here by scope and tested revision. Replace superseded routine raw logs; retain failure receipts only while they explain an unresolved issue or before their outcome is consolidated.
- Keep standard scanner outputs at existing fixed paths. Sonar-related material is excluded from deletion at the user's request.
- Keep source/patch backups, historical source fixtures, SQLite/WAL/SHM backups and settings/credential/configuration recovery files until recovery value is explicitly resolved. Never delete `reports` wholesale.
- Keep final weekly PDF/ODS and current chat verification images. Retiring old visual variants/helpers preserves only the summary, not the original visual evidence.
- A separate user-run command covers build `bin`/`obj`, installer `publish`, four old Setup files, three MCP check folders, Search coverage build outputs and weekly `_work`. It is not executed as part of this document cleanup. Installers 1.0.7 and 1.0.6 remain.
- Weekly `_work/node_modules` is a junction to an external shared cache. Remove only the junction; never follow it into the cache.

## Consolidation validation (2026-10-30)

Completed: pre-read secret scans, historical receipt comparison, source-reference inspection and Git whitespace checks. Removed 1,506 obsolete files (27,937,961 bytes before document-size changes). The 198 remaining baseline text files outside the four intended document edits retained their SHA-256 hashes, including pre-existing dirty source/test work. All 1,265 retained non-build report files matched their original paths, sizes and modification times. Sonar's 57 generated files and 20,816,849 bytes remained; no Sonar material was selected for deletion. Four chat reference images and recovery/source backups remain. Large artifact deletion is still a separate user-run command. No application test pass, commit, push, PR or background service is implied.
