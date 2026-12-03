# Run with PowerShell 7.4 or later.
$schema = Join-Path $PSScriptRoot '../../schemas/v1beta.json'
$cases = @(
    @{ valid = $true;  with = @{} }
    @{ valid = $true;  with = @{ secrets = @() } }
    @{ valid = $true;  with = @{ secrets = @('type=env,id=docker_auth,env=DOCKER_AUTH_CONFIG', 'type=file,id=license,src=secrets/license') } }
    @{ valid = $true;  with = @{ secrets = @('"src=files/a,b",type=file,id=license') } }
    @{ valid = $false; with = @{ secrets = 'id=token,env=TOKEN' } }
    @{ valid = $false; with = @{ secrets = @(@{ id = 'token'; env = 'TOKEN' }) } }
    @{ valid = $false; with = @{ secrets = @('') } }
    @{ valid = $false; with = @{ secrets = @('env=TOKEN') } }
    @{ valid = $false; with = @{ secrets = @('id=token,value=inline') } }
    @{ valid = $false; with = @{ secrets = @('id=token,env=TOKEN,value=inline') } }
    @{ valid = $false; with = @{ secrets = @('id=token,src=a"b') } }
)

foreach ($case in $cases) {
    $target = @{ type = 'test'; with = $case.with }
    $json = @{ targets = @{ app = 'build'; integration = $target; unit = 'test' } } | ConvertTo-Json -Depth 8
    $valid = Test-Json -Json $json -SchemaFile $schema -ErrorAction SilentlyContinue
    if ($valid -ne $case.valid) {
        throw "Expected schema validation to return $($case.valid) for $json"
    }
}
