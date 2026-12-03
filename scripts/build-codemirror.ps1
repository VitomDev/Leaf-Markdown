# Rebuilds src\LeafMarkdown\Web\codemirror.min.js, the CodeMirror 6 bundle behind Leaf's editor.
# The output is committed, so building Leaf doesn't need Node.js; run this only to move the pins.
#
#   .\scripts\build-codemirror.ps1
#
# The exact versions are in scripts\codemirror\package.json and package-lock.json (with their
# integrity hashes). To update, change the versions there, run "npm install" in scripts\codemirror,
# run this script, and update THIRD-PARTY-NOTICES.md.
# Requirements: Node.js 20+.

$ErrorActionPreference = 'Stop'
$dir = Join-Path $PSScriptRoot 'codemirror'
$out = Join-Path $PSScriptRoot '..\src\LeafMarkdown\Web\codemirror.min.js'

Push-Location $dir
try {
    npm ci --no-audit --no-fund --ignore-scripts
    if ($LASTEXITCODE) { throw 'npm ci failed' }
    # lang-html (and the CSS and JavaScript languages it pulls in) is swapped for a stub: see html-stub.js.
    npx --no-install esbuild entry.js --bundle --minify --format=iife --global-name=CM --legal-comments=none `
        '--alias:@codemirror/lang-html=./html-stub.js' --charset=utf8 --outfile=bundle.tmp.js
    if ($LASTEXITCODE) { throw 'esbuild failed' }

    $versions = (Get-Content package.json -Raw | ConvertFrom-Json).dependencies.PSObject.Properties |
        ForEach-Object { "$($_.Name) $($_.Value)" }
    $header = "/* CodeMirror 6 for Leaf Markdown (MIT, see THIRD-PARTY-NOTICES.md): $($versions -join ', ') */`n"
    [IO.File]::WriteAllText($out, $header + [IO.File]::ReadAllText((Join-Path $dir 'bundle.tmp.js')), [Text.UTF8Encoding]::new($false))
    Remove-Item bundle.tmp.js
} finally {
    Pop-Location
}

Write-Host "Wrote $((Resolve-Path $out).Path)"
Write-Host "SHA-256 $((Get-FileHash $out -Algorithm SHA256).Hash)"
