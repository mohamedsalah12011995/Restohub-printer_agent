# Credential file risk: `AppAuth.json` (Phase 2 record)

## What the file is

- Written by the agent's login dialog at runtime into
  `Environment.CurrentDirectory`
  (`PrintingAgent/Login.cs`, `SaveAuth`, `GetAuthSavedSettings`).
- Plaintext JSON with the fields `BranchPrintingCode`, `UserName`,
  `Password`, `Token`, `IsAuth`
  (`PrintingAgent/Models/Auth.cs`). Its content is a secret.

## Finding before remediation (verified without printing any value)

| Check | Result | Command basis |
|---|---|---|
| Tracked in the current index | Yes | `git ls-files` lists `PrintingAgent/bin/Debug/net48/AppAuth.json` |
| Present in history | Yes, commit `e389f01` ("upload print agent", the only commit) | `git log --oneline --all -- PrintingAgent/bin/Debug/net48/AppAuth.json` |
| Ignored by `.gitignore` before remediation | No | `git check-ignore` (matched nothing) |
| Local working-tree file | Preserved untouched throughout remediation | `Get-Item` (size `2095`, mtime `2026-10-21 17:31` unchanged) |

Consequence: as long as the file remains retrievable from git history,
**anyone with repository access holds a working login (email, password,
token) plus a branch printing code.** This is not fixable by an ignore
rule; see "Rotation (owner action)".

## Remediation implemented in this repository (no history rewrite)

1. `.gitignore` gained filename rules `AppAuth.json` and `AppSettings.json`
   (existing untracked copies anywhere in future are excluded; already-tracked
   copies are not silent-ignored by name, see note below).
2. The credential file was removed from the index while keeping the local
   file on disk:

   ```text
   git rm --cached "PrintingAgent/bin/Debug/net48/AppAuth.json"
   ```

   Verified afterwards:
   - local file still present (size/mtime unchanged, contents untouched);
   - `git check-ignore -v` now matches `.gitignore:21:AppAuth.json`;
   - the staged index shows the removal; the next owner commit will record
     the untracking.
3. The build/publish machinery was inspected. The SDK-style project has no
   copy rule for either json file and SDK default globs exclude `bin/**`, so
   no build step can reintroduce the credential into output directories;
   the file appears only because the login dialog writes it at runtime and
   the file was committed once manually.

## Rotation (owner action, cannot be done from this repository)

Because the committed version of `AppAuth.json` remains in history (rewriting
history is prohibited by this task), the following must happen through the
system owner:

1. Rotate the account password for the committed email (backend side).
2. Re-authenticate/refresh the token after rotation; the old token must be
   treated as valid until rotated.
3. Review whether the committed `BranchPrintingCode` must be re-issued or is
   acceptable to keep (branch routing identifier).
4. Confirm no other secret-bearing file is tracked
   (`git ls-files | findstr /I "AppAuth AppSettings"`).

Until rotation completes, treat the repository as containing live
credentials in history and restrict access accordingly.

## Standing rules

- `AppAuth.json` is environment-local; one per agent directory, never copied
  between environments, never committed, never printed in logs or reports.
- The isolated test agent directory (from
  `TestEnvironment/New-TestAgentDirectory.ps1`) is the only sanctioned place
  where a second credential file may exist; it is created *empty* and filled
  only by logging in there with the dedicated test account.
- `AppSettings.json` is also ignored by name now, but its repository copy
  (`PrintingAgent/bin/Debug/net48/AppSettings.json`) remains tracked; it is
  not a secret, yet the project docs forbid committing it. Untracking it is
  an owner decision (safe, no working-tree change: it is unmodified).
- Queue documents and capture files contain order/customer data and are also
  never committed.
