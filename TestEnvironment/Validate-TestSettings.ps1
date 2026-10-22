#Requires -Version 5.1
<#
.SYNOPSIS
    Read-only, fail-closed preflight validator for the isolated RestoHub
    print-agent TEST environment (Phase 2).

.DESCRIPTION
    Validates an isolated TEST AppSettings.json together with its planned
    queue/capture layout. The validator:

      - prints no secret values (no passwords, tokens, printing codes, or
        file contents). Structurally confirms AppAuth.json fields exist and
        are non-empty,
      - performs no HTTP/API calls, database access, or file writes,
      - starts no processes (never launches the agent or the mock printer),
      - fails closed when a backend cannot be positively identified as a
        dedicated TEST backend (blocklist hit, or host not recorded in the
        owner-maintained allowlist AllowedTestHosts.txt).

    Exit codes:
      0 = all mandatory checks passed
      1 = one or more mandatory checks FAILED (fail-closed)
      2 = misuse or internal error (fail-closed)

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\TestEnvironment\Validate-TestSettings.ps1 `
        -SettingsJson 'C:\ProgramData\RestoHub\PrintingAgentTest\Agent\AppSettings.json' `
        -CaptureDir  'C:\ProgramData\RestoHub\PrintingAgentTest\MockPrinterCaptures' `
        -ExpectedPrinterJson 'C:\ProgramData\RestoHub\PrintingAgentTest\Agent\ExpectedPrinter.json'
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true, Position = 0)]
    [string]$SettingsJson,

    # Optional; defaults to AppAuth.json next to the settings file.
    [string]$AuthJson,

    # Required: planned mock-printer capture directory for the test.
    [Parameter(Mandatory = $true)]
    [string]$CaptureDir,

    # Optional: test-only expected printer mapping (operator intent; the
    # backend payload itself must still be verified live before printing).
    [string]$ExpectedPrinterJson,

    # Owner-maintained allowlist of test backend host names.
    [string]$AllowedHostsList,

    [string]$RepoRoot,

    # Known-deployed production backend hosts. Extend only with owner
    # confirmation (a test host must never live on a production domain).
    [string[]]$ProductionHostBlockList = @('backend.wajba.ai'),

    # Documented production queue location.
    [string]$ProductionQueueDir = 'C:\ProgramData\RestoHub\PrintingAgent\PrintQueue'
)

$ErrorActionPreference = 'Stop'
$script:FailCount = 0
$script:WarnCount = 0

function Pass([string]$message) { Write-Host "[PASS] $message" }
function Fail([string]$message) {
    $script:FailCount++
    Write-Host "[FAIL] $message"
}
function Warn([string]$message) {
    $script:WarnCount++
    Write-Host "[WARN] $message"
}
function Note([string]$message) { Write-Host "[NOTE] $message" }

function RequirePass([bool]$condition, [string]$failMessage, [string]$passMessage) {
    if ($condition) { Pass $passMessage } else { Fail $failMessage }
}

# Resolves a path to a full absolute path. Does not require the path to exist.
function Get-FullPathNoSlash([string]$path) {
    if ([string]::IsNullOrWhiteSpace($path)) { return $null }
    $expanded = [Environment]::ExpandEnvironmentVariables($path.Trim()).Replace('/', '\')
    if ($expanded -match '^"(.*)"$') { $expanded = $Matches[1] }
    if ([string]::IsNullOrWhiteSpace($expanded)) { return $null }
    return [System.IO.Path]::GetFullPath($expanded)
}

# Directory form of a path with a consistent trailing slash.
function Get-SlashDir([string]$path) {
    if ([string]::IsNullOrEmpty($path)) { return $null }
    if ($path.EndsWith('\')) { return $path }
    return $path + '\'
}

function Test-Inside([string]$candidateDir, [string]$containerDir) {
    if ([string]::IsNullOrEmpty($candidateDir) -or [string]::IsNullOrEmpty($containerDir)) { return $false }
    return $candidateDir.StartsWith($containerDir, [System.StringComparison]::OrdinalIgnoreCase)
}

function Get-JsonProperty([object]$object, [string]$name) {
    if ($null -eq $object) { return $null }
    $property = $object.PSObject.Properties[$name]
    if ($null -eq $property) { return $null }
    return $property.Value
}

function Test-Placeholder([string]$value) {
    return (-not [string]::IsNullOrWhiteSpace($value)) -and (($value -like '*<*') -or ($value -like '*>*'))
}

function Test-HasNonPlaceholderValue([object]$object, [string]$name) {
    $value = Get-JsonProperty $object $name
    if ([string]::IsNullOrWhiteSpace($value)) { return $false }
    return (-not (Test-Placeholder $value))
}

try {
    Write-Host '=== RestoHub print agent: read-only test-environment preflight validation ==='
    Write-Host ('Time (UTC): {0}' -f [DateTime]::UtcNow.ToString('yyyy-MM-dd HH:mm:ssZ'))
    Write-Host 'No secrets are printed; no API calls are made; no files are written.'
    Write-Host ''

    if ([string]::IsNullOrEmpty($AllowedHostsList)) {
        $AllowedHostsList = Join-Path $PSScriptRoot 'AllowedTestHosts.txt'
    }
    if ([string]::IsNullOrEmpty($RepoRoot)) {
        $RepoRoot = Split-Path -Parent $PSScriptRoot
    }
    $repoRootDir = Get-SlashDir (Get-FullPathNoSlash $RepoRoot)
    if (-not (Test-Path -LiteralPath ($repoRootDir.TrimEnd('\')) -PathType Container) -or
        -not (Test-Path (Join-Path ($repoRootDir.TrimEnd('\')) 'PrintingAgent.sln'))) {
        Warn ('Repo root "{0}" could not be confirmed (PrintingAgent.sln not found); repository-containment checks are degraded.' -f ($repoRootDir.TrimEnd('\')))
        $repoRootDir = $null
    }

    $agentBinDir = $null
    $agentObjDir = $null
    if ($repoRootDir) {
        $agentBinDir = Get-SlashDir (Join-Path ($repoRootDir.TrimEnd('\')) 'PrintingAgent\bin')
        $agentObjDir = Get-SlashDir (Join-Path ($repoRootDir.TrimEnd('\')) 'PrintingAgent\obj')
    }

    # ---------------------------------------------------------------- settings file
    $queueDir = $null
    $settingsFileFullPath = Get-FullPathNoSlash $SettingsJson
    if ([string]::IsNullOrEmpty($settingsFileFullPath) -or
        -not (Test-Path -LiteralPath $settingsFileFullPath -PathType Leaf)) {
        Fail ('Test AppSettings.json not found at "{0}".' -f $settingsFileFullPath)
    }
    else {
        $settingsDir = Get-SlashDir (Split-Path -Parent $settingsFileFullPath)
        $settings = $null
        try {
            $settings = Get-Content -LiteralPath $settingsFileFullPath -Raw | ConvertFrom-Json
            Pass ('Test AppSettings.json exists and parses as JSON: {0}' -f $settingsFileFullPath)
        }
        catch {
            Fail ('Test AppSettings.json does not parse as JSON: {0}' -f $settingsFileFullPath)
        }

        if ($null -ne $settings) {
            # ---------- isolated copy, never the dev/repo agent directory ----------
            $settingsInBuildOutput = $false
            if ($agentBinDir -and (Test-Inside $settingsDir $agentBinDir)) { $settingsInBuildOutput = $true }
            if ($agentObjDir -and (Test-Inside $settingsDir $agentObjDir)) { $settingsInBuildOutput = $true }
            RequirePass (-not $settingsInBuildOutput) `
                ('Test AppSettings.json must NOT live in the repository build output; it must be an isolated copy outside the repo.') `
                ('Test AppSettings.json is an isolated copy outside the repository build output.')

            $settingsInProdLocation = Test-Inside $settingsDir (Get-SlashDir (Get-FullPathNoSlash 'C:\ProgramData\RestoHub\PrintingAgent'))
            RequirePass (-not $settingsInProdLocation) `
                'Test AppSettings.json must not sit inside the documented production agent installation C:\ProgramData\RestoHub\PrintingAgent.' `
                'Test AppSettings.json is not inside the production agent installation.'

            # ---------- contract paths (fixed in both environments; environment is selected by ServerURL) ----------
            $contract = @{
                'SignalrURL'                   = 'PrintingHub'
                'AuthAPI'                      = 'Auth/login/printingAgent'
                'GetOrderRecipeAPI'            = 'Order/GetOrderRDLC'
                'UpdateOrderPrintingStatusAPI' = 'Order/SetPrintedOrderItems'
            }
            foreach ($key in @('SignalrURL', 'AuthAPI', 'GetOrderRecipeAPI', 'UpdateOrderPrintingStatusAPI')) {
                $value = [string](Get-JsonProperty $settings $key)
                $expected = $contract[$key]
                $matchesContract = (-not [string]::IsNullOrWhiteSpace($value)) -and ($value.Trim() -eq $expected)
                RequirePass $matchesContract `
                    ('Contract path {0} must be exactly "{1}" (never empty, never changed).' -f $key, $expected) `
                    ('Contract path {0} matches the documented contract.' -f $key)
            }

            foreach ($key in @('WhatsAppSendMessageAPI', 'WhatsAppSendDocumentAPI')) {
                $value = [string](Get-JsonProperty $settings $key)
                if ([string]::IsNullOrWhiteSpace($value) -or (Test-Placeholder $value)) {
                    Warn ('{0} is empty or still a template placeholder; WhatsApp delivery is best-effort and may log a failure. If the test order has a customer phone, provide a test-safe value (checklist D4).' -f $key)
                }
                elseif ($value -match '://') {
                    Fail ('{0} must be a backend-relative path, not an absolute URL (it is concatenated to ServerURL).' -f $key)
                }
            }

            # ---------- backend URL ----------
            $serverUrl = [string](Get-JsonProperty $settings 'ServerURL')
            if ([string]::IsNullOrWhiteSpace($serverUrl)) {
                Fail 'ServerURL is empty; the test agent has no backend to target.'
            }
            else {
                if (($serverUrl -like '*<TEST_BACKEND_HOST>*') -or (Test-Placeholder $serverUrl)) {
                    Fail 'ServerURL still contains a template placeholder; the owner-supplied dedicated test backend URL is required.'
                }
                else {
                    $parsedUri = $null
                    $isValidUri = [System.Uri]::TryCreate($serverUrl, [System.UriKind]::Absolute, [ref]$parsedUri)
                    if (-not $isValidUri) {
                        Fail 'ServerURL is not a valid absolute URL.'
                    }
                    else {
                        $hostName = $parsedUri.Host.ToLowerInvariant()
                        $trailingSlashOk = $serverUrl.Trim().EndsWith('/')
                        RequirePass $trailingSlashOk `
                            'ServerURL must end with a trailing / (the agent concatenates SignalR and API paths without adding a slash).' `
                            'ServerURL ends with the required trailing /.'

                        if ($parsedUri.Scheme -eq 'https') { Pass 'ServerURL uses https.' }
                        else { Warn ('ServerURL does not use https. Acceptable only for a locally-run test backend; owner must confirm that no other host listens on this address.') }

                        Write-Host ('[INFO] ServerURL host (non-secret): {0}' -f $hostName)

                        # ---- known-production blocklist ----
                        $hostOnBlockList = $false
                        foreach ($blocked in $ProductionHostBlockList) {
                            if ([string]::IsNullOrWhiteSpace($blocked)) { continue }
                            if ($hostName -eq $blocked.ToLowerInvariant()) { $hostOnBlockList = $true }
                        }
                        RequirePass (-not $hostOnBlockList) `
                            ('ServerURL host matches the KNOWN PRODUCTION blocklist ({0}); a production/deployed host must never be used for the test.' -f (($ProductionHostBlockList | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }) -join ', ')) `
                            'ServerURL host is not on the known-production blocklist.'

                        # ---- owner allowlist: fail closed ----
                        $allowListEntries = @()
                        if (Test-Path -LiteralPath $AllowedHostsList -PathType Leaf) {
                            $allowListEntries = (Get-Content -LiteralPath $AllowedHostsList -ErrorAction SilentlyContinue) |
                                ForEach-Object { ($_ -as [string]) } |
                                ForEach-Object { if ($null -ne $_) { $_.Trim() } } |
                                Where-Object { $_ -and (-not $_.StartsWith('#')) }
                        }
                        if ($allowListEntries.Count -eq 0) {
                            Fail ('Fail-closed: the owner-maintained allowlist "{0}" is missing or empty. No backend can be positively identified as the dedicated TEST backend. The environment owner must record the exact test backend host in this file.' -f $AllowedHostsList)
                        }
                        else {
                            $hostAllowed = $false
                            foreach ($entry in $allowListEntries) {
                                if (-not [string]::IsNullOrWhiteSpace($entry) -and ($hostName -eq $entry.ToLowerInvariant())) { $hostAllowed = $true }
                            }
                            RequirePass $hostAllowed `
                                ('Fail-closed: ServerURL host is NOT in the owner-confirmed test allowlist "{0}"; the backend cannot be positively verified as the dedicated test backend.' -f $AllowedHostsList) `
                                'ServerURL host is explicitly recorded by the environment owner as the dedicated TEST backend host.'
                        }
                    }
                }
            }

            # ---------- queue directory ----------
            $queueDirectoryValue = [string](Get-JsonProperty $settings 'QueueDirectory')
            if ([string]::IsNullOrWhiteSpace($queueDirectoryValue)) {
                Fail 'QueueDirectory is missing; the queue would fall back to a CWD-dependent default and could be mislaid next to the agent.'
            }
            else {
                if (Test-Placeholder $queueDirectoryValue) {
                    Fail 'QueueDirectory still contains a template placeholder.'
                }
                elseif (-not [System.IO.Path]::IsPathRooted($queueDirectoryValue.Replace('/', '\'))) {
                    Fail 'QueueDirectory must be an absolute path for the isolated test (it must not depend on the invoking working directory).'
                }
                else {
                    $queueDir = Get-SlashDir (Get-FullPathNoSlash $queueDirectoryValue)
                    Pass ('QueueDirectory is absolute: {0}' -f ($queueDir.TrimEnd('\')))

                    $queueInRepo = $false
                    if ($repoRootDir -and (Test-Inside $queueDir $repoRootDir)) { $queueInRepo = $true }
                    RequirePass (-not $queueInRepo) `
                        ('QueueDirectory must be outside the repository so it cannot collide with tracked build artifacts or commit evidence: {0}' -f ($queueDir.TrimEnd('\'))) `
                        'QueueDirectory is outside the repository.'

                    $prodQueueDir = Get-SlashDir (Get-FullPathNoSlash $ProductionQueueDir)
                    $queueOverlapsProduction = (Test-Inside $queueDir $prodQueueDir) -or (Test-Inside $prodQueueDir $queueDir)
                    RequirePass (-not $queueOverlapsProduction) `
                        ('QueueDirectory must be distinct from the documented production queue path {0}.' -f ($prodQueueDir.TrimEnd('\'))) `
                        'QueueDirectory is distinct from the production queue path.'

                    if (Test-Path -LiteralPath ($queueDir.TrimEnd('\')) -PathType Container) {
                        $staleLock = Join-Path ($queueDir.TrimEnd('\')) '.printing-agent.lock'
                        if (Test-Path -LiteralPath $staleLock) {
                            Warn ('Queue directory already contains a .printing-agent.lock: it may be shared with a previous or running agent instance. Use a NEW, EMPTY queue directory (checklist E2).')
                        }
                        $existingJobs = @(Get-ChildItem -LiteralPath ($queueDir.TrimEnd('\')) -Filter 'job-*.json' -ErrorAction SilentlyContinue)
                        if ($existingJobs.Count -gt 0) {
                            Warn ('Queue directory already contains job documents; the test must use a new, empty queue (checklist E2).')
                        }
                        else {
                            Pass 'Queue directory contains no existing job documents.'
                        }
                    }
                    else {
                        Note 'Queue directory does not exist yet; the agent creates it at startup. The isolation script creates it in advance.'
                    }
                }
            }
        }
    }
    Write-Host ''

    # ---------------------------------------------------------------- capture dir
    $captureDirFullPath = Get-FullPathNoSlash $CaptureDir
    if ([string]::IsNullOrEmpty($captureDirFullPath)) {
        Fail 'CaptureDir is required (the mock printer --output directory for the test).'
    }
    else {
        if (Test-Placeholder $CaptureDir) {
            Fail 'CaptureDir still contains a template placeholder.'
        }
        elseif (-not [System.IO.Path]::IsPathRooted($CaptureDir.Replace('/', '\'))) {
            Fail 'CaptureDir must be an absolute path for the isolated test.'
        }
        else {
            $captureDir = Get-SlashDir $captureDirFullPath
            Pass ('Capture directory is absolute: {0}' -f ($captureDir.TrimEnd('\')))

            $captureInBuildOutput = $false
            if ($agentBinDir -and (Test-Inside $captureDir $agentBinDir)) { $captureInBuildOutput = $true }
            if ($agentObjDir -and (Test-Inside $captureDir $agentObjDir)) { $captureInBuildOutput = $true }
            RequirePass (-not $captureInBuildOutput) `
                'Capture directory must not be inside the tracked repository build output.' `
                'Capture directory is outside the tracked repository build output.'

            if ($repoRootDir -and (Test-Inside $captureDir $repoRootDir)) {
                Warn 'Capture directory is inside the repository; captures can contain order/customer data and must never be committed. Prefer the isolated C:\ProgramData\RestoHub\PrintingAgentTest\MockPrinterCaptures location.'
            }
        }
    }

    # queue vs capture separation
    if ($queueDir -and $captureDir) {
        $captureDistinctFromQueue = (-not (Test-Inside $queueDir $captureDir)) -and (-not (Test-Inside $captureDir $queueDir))
        RequirePass $captureDistinctFromQueue `
            ('Queue directory and capture directory must be distinct paths.') `
            'Queue and capture directories are distinct.'
    }
    Write-Host ''

    # ---------------------------------------------------------------- auth file (structure only; values never printed)
    $authFileFullPath = $AuthJson
    if ([string]::IsNullOrWhiteSpace($authFileFullPath)) {
        if ($settingsFileFullPath -and (Test-Path -LiteralPath $settingsFileFullPath -PathType Leaf)) {
            $authFileFullPath = Join-Path (Split-Path -Parent $settingsFileFullPath) 'AppAuth.json'
        }
    }
    if ([string]::IsNullOrWhiteSpace($authFileFullPath) -or
        -not (Test-Path -LiteralPath $authFileFullPath -PathType Leaf)) {
        Fail ('Dedicated-test AppAuth.json not found at "{0}". Perform the login in the isolated TEST agent directory with the DEDICATED test account; never copy a production or repository credential file.' -f $authFileFullPath)
    }
    else {
        $auth = $null
        try {
            $auth = Get-Content -LiteralPath $authFileFullPath -Raw | ConvertFrom-Json
            Pass ('AppAuth.json exists and parses as JSON: {0} (values will not be printed).' -f $authFileFullPath)
        }
        catch {
            Fail ('AppAuth.json does not parse as JSON: {0}' -f $authFileFullPath)
        }
        if ($null -ne $auth) {
            $authOk = $true
            foreach ($fieldName in @('BranchPrintingCode', 'UserName', 'Password', 'Token')) {
                if (-not (Test-HasNonPlaceholderValue $auth $fieldName)) {
                    $authOk = $false
                    if (Test-Placeholder ([string](Get-JsonProperty $auth $fieldName))) {
                        Warn ('AppAuth.json field {0} still contains a template placeholder.' -f $fieldName)
                    }
                    else {
                        Fail ('AppAuth.json field {0} is missing or empty.' -f $fieldName)
                    }
                }
            }
            if ($authOk) {
                Pass 'AppAuth.json has all required credential fields present (values are never included in the output).'
            }

            $authDir = Get-SlashDir (Split-Path -Parent (Get-FullPathNoSlash $authFileFullPath))
            if ($repoRootDir -and (Test-Inside $authDir $repoRootDir)) {
                & git check-ignore -q -- $authFileFullPath 2>$null
                $ignored = ($LASTEXITCODE -eq 0)
                if (-not $ignored) {
                    Fail ('AppAuth.json inside the repository is NOT covered by .gitignore; it remains at risk of being committed.')
                }
                else {
                    Pass 'AppAuth.json inside the repository is covered by .gitignore (cannot be committed again).'
                }
            }
            else {
                Note 'AppAuth.json is outside the repository (isolated test agent directory), so it is inherently untracked.'
            }
        }
    }
    Write-Host ''

    # ---------------------------------------------------------------- expected printer mapping (operator intent)
    if (-not [string]::IsNullOrWhiteSpace($ExpectedPrinterJson)) {
        if (-not (Test-Path -LiteralPath (Get-FullPathNoSlash $ExpectedPrinterJson) -PathType Leaf)) {
            Fail ('ExpectedPrinterJson not found at "{0}".' -f $ExpectedPrinterJson)
        }
        else {
            $expectedPrinter = $null
            try {
                $expectedPrinter = Get-Content -LiteralPath (Get-FullPathNoSlash $ExpectedPrinterJson) -Raw | ConvertFrom-Json
            }
            catch {
                Fail 'ExpectedPrinterJson does not parse as JSON.'
            }
            if ($null -ne $expectedPrinter) {
                $ip = [string](Get-JsonProperty $expectedPrinter 'IPAddress')
                $portValue = [string](Get-JsonProperty $expectedPrinter 'Port')
                $portAsInt = 0
                $portOk = [int]::TryParse($portValue, [ref]$portAsInt)
                $loopbackOk = ($ip -eq '127.0.0.1') -and $portOk -and ($portAsInt -eq 19100)
                RequirePass $loopbackOk `
                    'Expected printer mapping must target IPAddress=127.0.0.1 and Port=19100 (actual values do not match).' `
                    'Expected printer mapping targets the mock printer at 127.0.0.1:19100.'
                Note 'This file records operator intent ONLY. The live backend payload must be verified to return the loopback printer before printing (docs/LiveBackendIntegrationTest.md step L6); the agent reads the printer from the backend payload, never from AppSettings.json.'
            }
        }
    }
    else {
        Note 'ExpectedPrinterJson not supplied; the loopback-target check was skipped (live payload verification remains mandatory).'
    }
    Write-Host ''

    # ---------------------------------------------------------------- summary
    Write-Host '=== Summary ==='
    Write-Host ('Failed mandatory checks : {0}' -f $script:FailCount)
    Write-Host ('Warnings                : {0}' -f $script:WarnCount)
    Write-Host ''
    Write-Host 'What the validator cannot see (owner must still confirm; TestEnvironment/PrerequisiteChecklist.md sign-off):'
    Write-Host '  - test database/tenant/branch identifiers (backend-side; no local evidence exists),'
    Write-Host '  - audit of EVERY test-branch printer row (only the loopback row must match the test order),'
    Write-Host '  - the approved one-test-order creation path and its customer-data safety,'
    Write-Host '  - the authorized read-only status verifier,'
    Write-Host '  - rotation status of any credential previously committed to git history (docs/CredentialFileRisk.md).'
    Write-Host ''
    if ($script:FailCount -gt 0) {
        Write-Host 'RESULT: FAIL (fail-closed). Do not start the agent or the mock printer; do not create a test order.'
        exit 1
    }

    Write-Host 'RESULT: PASS. The local test configuration is consistent and isolated.'
    Write-Host 'This remains a LOCAL preflight; the live L0 gate (docs/LiveBackendIntegrationTest.md) and the checklist sign-off are still required before any order is created.'
    exit 0
}
catch {
    Write-Host ('[ERROR] Validator failed internally (fail-closed): {0}' -f $_.Exception.Message)
    exit 2
}
