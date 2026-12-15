<#
.SYNOPSIS
  Downloads the sherpa-onnx English keyword-spotting model into src\HeyClaudeListener\models\kws\.

.DESCRIPTION
  Source: official sherpa-onnx GitHub releases, "kws-models" tag
  https://github.com/k2-fsa/sherpa-onnx/releases/tag/kws-models
  Model: sherpa-onnx-kws-zipformer-gigaspeech-3.3M-2024-01-01 (Apache 2.0)

  The archive is extracted in a fresh temp folder and only the files the app needs are copied.
  Safe to re-run; it skips the download if the files are already there (use -Force to refresh).
#>
param([switch]$Force)

$ErrorActionPreference = 'Stop'
$name = 'sherpa-onnx-kws-zipformer-gigaspeech-3.3M-2024-01-01'
$url  = "https://github.com/k2-fsa/sherpa-onnx/releases/download/kws-models/$name.tar.bz2"
$dest = Join-Path $PSScriptRoot '..\src\HeyClaudeListener\models\kws' | Resolve-Path -ErrorAction SilentlyContinue
if (-not $dest) {
    $dest = Join-Path $PSScriptRoot '..\src\HeyClaudeListener\models\kws'
    New-Item -ItemType Directory -Force $dest | Out-Null
    $dest = Resolve-Path $dest
}

$need = 'tokens.txt', 'bpe.model'
if (-not $Force -and ($need | ForEach-Object { Test-Path (Join-Path $dest $_) }) -notcontains $false `
    -and (Get-ChildItem $dest -Filter 'encoder*.onnx')) {
    Write-Host "Model already present in $dest (use -Force to re-download)."
    return
}

$work = Join-Path ([IO.Path]::GetTempPath()) ("hcl-kws-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $work | Out-Null
try {
    $archive = Join-Path $work "$name.tar.bz2"
    Write-Host "Downloading $url"
    Invoke-WebRequest -Uri $url -OutFile $archive -UseBasicParsing
    Write-Host "Extracting"
    tar -xjf $archive -C $work
    if ($LASTEXITCODE -ne 0) { throw "tar failed ($LASTEXITCODE)" }

    $src = Join-Path $work $name
    # Prefer the int8 epoch-12 chunk-16 files (smallest, fast on CPU); keep fp32 too if int8 is missing.
    $files = Get-ChildItem $src -File | Where-Object {
        $_.Name -in @('tokens.txt', 'bpe.model', 'bpe.vocab', 'keywords.txt', 'README.md') -or
        ($_.Extension -eq '.onnx')
    }
    foreach ($f in $files) { Copy-Item $f.FullName -Destination $dest -Force }
    Write-Host "Copied to ${dest}:"
    Get-ChildItem $dest -File | ForEach-Object { "  {0,-60} {1,10:N0} bytes" -f $_.Name, $_.Length }
}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
