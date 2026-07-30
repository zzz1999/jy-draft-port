[CmdletBinding()]
param(
    [Parameter()]
    [string] $CompilerPath,

    [Parameter()]
    [string] $SourcePath = "native/upstream/jy-draftc.cpp",

    [Parameter()]
    [string] $OutputPath = "src/JYDraftPort.App/tools/jy-draftc.exe"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))

function Get-RepositoryPath {
    param(
        [Parameter(Mandatory)]
        [string] $Path
    )

    if ([IO.Path]::IsPathRooted($Path)) {
        return [IO.Path]::GetFullPath($Path)
    }

    return [IO.Path]::GetFullPath((Join-Path $repoRoot $Path))
}

function Find-Compiler {
    param(
        [Parameter()]
        [string] $RequestedCompiler
    )

    $candidates = [Collections.Generic.List[string]]::new()
    if (-not [string]::IsNullOrWhiteSpace($RequestedCompiler)) {
        $candidates.Add($RequestedCompiler)
    }
    elseif (-not [string]::IsNullOrWhiteSpace($env:CXX)) {
        $candidates.Add($env:CXX)
    }

    $candidates.Add("C:\msys64\mingw64\bin\g++.exe")
    $candidates.Add("C:\msys64\ucrt64\bin\g++.exe")
    $candidates.Add("x86_64-w64-mingw32-g++.exe")
    $candidates.Add("g++.exe")

    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            return (Resolve-Path -LiteralPath $candidate).Path
        }

        $command = Get-Command -Name $candidate -CommandType Application -ErrorAction SilentlyContinue |
            Select-Object -First 1
        if ($null -ne $command) {
            return $command.Source
        }
    }

    throw "No x64 MinGW-w64 C++ compiler was found. Install MSYS2 MINGW64 GCC or pass -CompilerPath."
}

$source = Get-RepositoryPath -Path $SourcePath
$output = Get-RepositoryPath -Path $OutputPath

if (-not (Test-Path -LiteralPath $source -PathType Leaf)) {
    throw "The upstream source file does not exist: $source"
}

$expectedSourceHash = "5164EDF7FA9CF44A6FF3AC618DDE54FBBA638644B6123A243A2AEB205323F1C7"
$actualSourceHash = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
if ($actualSourceHash -ne $expectedSourceHash) {
    throw "The upstream source bytes differ from pinned commit 130aa03ab9e932d0f7062eec4b95d046a5985b97."
}

$compiler = Find-Compiler -RequestedCompiler $CompilerPath
$compilerTarget = (& $compiler -dumpmachine | Out-String).Trim()
if ($LASTEXITCODE -ne 0) {
    throw "The compiler failed while reporting its target: $compiler"
}
if ($compilerTarget -notmatch "^x86_64-.*mingw") {
    throw "The compiler target '$compilerTarget' is not an x64 MinGW-w64 target."
}

$outputDirectory = Split-Path -Parent $output
[IO.Directory]::CreateDirectory($outputDirectory) | Out-Null

$compilerArguments = @(
    "-std=c++17"
    "-O2"
    "-municode"
    "-Wall"
    "-Wextra"
    "-static"
    "-static-libgcc"
    "-static-libstdc++"
    "-o"
    $output
    $source
)

Write-Host "Compiling the unmodified upstream source."
Write-Host "Compiler: $compiler"
Write-Host "Target:   $compilerTarget"
Write-Host "Source:   $source"
Write-Host "Output:   $output"

& $compiler @compilerArguments
if ($LASTEXITCODE -ne 0) {
    throw "The native build failed with exit code $LASTEXITCODE."
}
if (-not (Test-Path -LiteralPath $output -PathType Leaf)) {
    throw "The compiler completed without producing the expected executable: $output"
}

$artifact = Get-Item -LiteralPath $output
$hash = (Get-FileHash -LiteralPath $output -Algorithm SHA256).Hash
Write-Host "Built $($artifact.Length) bytes."
Write-Host "SHA-256: $hash"
