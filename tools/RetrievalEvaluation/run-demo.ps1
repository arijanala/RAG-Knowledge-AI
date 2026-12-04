param(
    [string]$BaseUrl = "http://localhost:5085",
    [int]$K = 2,
    [ValidatePattern('^[A-Za-z0-9._-]+$')]
    [string]$Label = "vector-only"
)

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$casesPath = "tools/RetrievalEvaluation/evaluation/demo-cases.json"
$reportPath = "tools/RetrievalEvaluation/evaluation/results/$Label.json"
$exitCode = 1

Push-Location $repoRoot
try {
    & dotnet run --project tools/RetrievalEvaluation -- `
        --cases $casesPath `
        --seed-demo `
        --base-url $BaseUrl `
        -k $K `
        --label $Label `
        --out $reportPath
    $exitCode = $LASTEXITCODE
}
finally {
    Pop-Location
}

if ($exitCode -ne 0) {
    exit $exitCode
}
