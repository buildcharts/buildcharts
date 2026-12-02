# Run with PowerShell 7: pwsh -File test/Validate-TargetDependencySchema.ps1
$ErrorActionPreference = 'Stop'
$schema = Join-Path $PSScriptRoot '../schemas/v1beta.json'
$cases = @(
    @{ Name = 'no build'; Valid = $true; Json = '{"targets":{"package.json":"lint"}}' }
    @{ Name = 'multiple builds and dependencies'; Valid = $true; Json = '{"targets":{"backend":"build","frontend":"build","app":{"type":"docker","depends_on":{"build":"backend","assets":"frontend"}}}}' }
    @{ Name = 'sequence entry'; Valid = $true; Json = '{"targets":{"app":[{"type":"test","depends_on":{"build":"backend"}}]}}' }
    @{ Name = 'type array'; Valid = $true; Json = '{"targets":{"app":{"type":["test","docker"],"depends_on":{"build":"backend"}}}}' }
    @{ Name = 'explicit context override'; Valid = $true; Json = '{"targets":{"app":{"type":"docker","with":{"contexts":{"build":"target:backend"}}}}}' }
    @{ Name = 'dependency sequence'; Valid = $false; Json = '{"targets":{"app":{"type":"docker","depends_on":["backend"]}}}' }
    @{ Name = 'dependency number'; Valid = $false; Json = '{"targets":{"app":{"type":"docker","depends_on":{"build":42}}}}' }
    @{ Name = 'empty reference'; Valid = $false; Json = '{"targets":{"app":{"type":"docker","depends_on":{"build":""}}}}' }
    @{ Name = 'invalid context name'; Valid = $false; Json = '{"targets":{"app":{"type":"docker","depends_on":{"bad-name":"backend"}}}}' }
    @{ Name = 'null dependencies'; Valid = $false; Json = '{"targets":{"app":{"type":"docker","depends_on":null}}}' }
)
foreach ($case in $cases) {
    $result = Test-Json -Json $case.Json -SchemaFile $schema -ErrorAction SilentlyContinue
    if ($result -ne $case.Valid) {
        throw "Schema case '$($case.Name)' expected $($case.Valid), got $result."
    }
    Write-Output "PASS $($case.Name)"
}
