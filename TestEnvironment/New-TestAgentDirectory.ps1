#Requires -Version 5.1
<#
.SYNOPSIS
    (Write tool; to be executed by the operator.) Builds the isolated TEST
    agent directory structure for the one-order live integration test.

.DESCRIPTION
    Creates ONLY local, test-only directories:

        <TestRoot>\Agent                 (copied build output, WITHOUT
                                          AppSettings.json, AppAuth.json,
                                          and any PrintQueue content)
        <TestRoot>\PrintQueue            (new, empty durable queue)
        <TestRoot>\MockPrinterCaptures   (capture directory for the mock)

    It then writes <TestRoot>\Agent\AppSettings.json from
    TestEnvironment\AppSettings.mock.example.json with the QueueDirectory
    patched to the isolated path and ServerURL still left as the
    <TEST_BACKEND_HOST> placeholder (fail-closed: the agent cannot start
    against any environment until the owner-supplied URL is inserted).

    The script never launches the agent or the mock printer, never touches
    production paths, and never copies credential files.

    It refuses to overwrite: an existing <TestRoot>\Agent directory, an
    existing <TestRoot>\PrintQueue directory with job documents, or a
    missing build output with RDLC files.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\TestEnvironment\New-TestAgentDirectory.ps1 `
        -TestRoot 'C:\ProgramData\RestoHub\PrintingAgentTest'
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true, Position = 0)]
    [string]$TestRoot
)

$ErrorActionPreference = 'Stop'

# Resolve repo root from the script location (TestEnvironment).
$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not (Test-Path (Join-Path $repoRoot 'PrintingAgent.sln'))) {
    throw 'Cannot locate repository root (PrintingAgent.sln missing); aborting.'
}

$buildOut = Join-Path $repoRoot 'PrintingAgent\bin\Debug\net48'
if (-not (Test-Path (Join-Path $buildOut 'PrintingAgent.exe'))) {
    throw ('Build output not found at {0}; build the agent first with a separate, trackable artifact policy (see docs/CredentialFileRisk.md).' -f $buildOut)
}

$agentDir    = Join-Path $TestRoot 'Agent'
$queueDir    = Join-Path $TestRoot 'PrintQueue'
$captureDir  = Join-Path $TestRoot 'MockPrinterCaptures'

# Fail-closed guards: never destroy an existing test setup.
foreach ($requiredEmptyDir in @($agentDir, $queueDir, $captureDir)) {
    if (Test-Path $requiredEmptyDir) {
        throw ('Target already exists: {0}. Choose a NEW test root; the isolation script never merges or deletes existing test queues.' -f $requiredEmptyDir)
    }
}

New-Item -ItemType Directory -Force $agentDir, $queueDir, $captureDir | Out-Null

# Copy the build output, excluding local credential and configuration files.
$excludedNames = @('AppSettings.json', 'AppAuth.json')
Get-ChildItem -LiteralPath $buildOut -File | Where-Object {
    -not ($excludedNames -contains $_.Name)
} | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination $agentDir
}

# Verify the RDLC receipt templates are next to the exe (deployment requirement).
$missingRdlc = @()
foreach ($rdlc in @('OrderReceipt.rdlc', 'DineInReceipt.rdlc', 'DriveThruReceipt.rdlc', 'SubOrderReceipt.rdlc')) {
    if (-not (Test-Path (Join-Path $agentDir $rdlc))) {
        $missingRdlc += $rdlc
    }
}
if ($missingRdlc.Count -gt 0) {
    throw ('The build output is missing receipt templates: {0}. The agent cannot render receipts safely; aborting.' -f ($missingRdlc -join ', '))
}

# Write the test AppSettings.json from the template (placeholders intact).
$templatePath = Join-Path $PSScriptRoot 'AppSettings.mock.example.json'
$template = Get-Content -LiteralPath $templatePath -Raw | ConvertFrom-Json
$template.ServerURL = 'https://<TEST_BACKEND_HOST>/'
$template.QueueDirectory = $queueDir
$template.MaxPrintAttempts = 5
$template |
    ConvertTo-Json -Depth 5 |
    Set-Content -LiteralPath (Join-Path $agentDir 'AppSettings.json') -Encoding UTF8

# Copy the operator-intent printer mapping template.
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'expected-printer.example.json') `
    -Destination (Join-Path $agentDir 'ExpectedPrinter.json')

Write-Host 'Isolated test agent directory prepared (fail-closed state).'
Write-Host ('  Agent      : {0}' -f $agentDir)
Write-Host ('  Queue      : {0} (new, empty, outside the production agent layout)' -f $queueDir)
Write-Host ('  Captures   : {0}' -f $captureDir)
Write-Host ''
Write-Host 'AppSettings.json placeholders left intentionally failing: ServerURL is still <TEST_BACKEND_HOST>.'
Write-Host ''
Write-Host 'Next owner/operator steps (docs/LiveBackendIntegrationTest.md L0-L12):'
Write-Host ('  1. Owner records the dedicated TEST backend host in {0} (host only).' -f (Join-Path $PSScriptRoot 'AllowedTestHosts.txt'))
Write-Host '  2. Owner supplies the dedicated test agent credentials through the approved secret channel and records the test tenant/branch on the checklist.'
Write-Host '  3. Replace <TEST_BACKEND_HOST> in Agent\AppSettings.json with the owner-supplied URL (trailing /).'
Write-Host ('  4. Run the read-only validator: TestEnvironment\Validate-TestSettings.ps1 -SettingsJson "{0}\AppSettings.json" -CaptureDir "{1}" -ExpectedPrinterJson "{2}\ExpectedPrinter.json" -AuthJson "{0}\AppAuth.json" (after the login writes AppAuth.json).' -f $agentDir, $captureDir, $agentDir)
Write-Host '  5. Complete TestEnvironment\PrerequisiteChecklist.md sign-off. Until then no order is ever created.'
Write-Host '  6. Later (after the sign-off): start the mock on 127.0.0.1:19100 with --output pointing at the capture directory above.'
