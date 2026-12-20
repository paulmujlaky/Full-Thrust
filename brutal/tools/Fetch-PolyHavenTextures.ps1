# Poly Haven texture sets (CC0) for terrain materials, as data/textures/terrain/<id>/<id>_<map>_<resolution>.jpg; see its NOTICE.md.
param(

    [Parameter(Mandatory)]
    [string[]]$Id,

    [ValidateSet('1k', '2k')]
    [string]$Resolution = '2k',

    [string]$Output = (Join-Path (Split-Path $PSScriptRoot) 'data/textures/terrain')

)

$ErrorActionPreference = 'Stop'
$headers = @{ 'User-Agent' = 'asset-fetch' }

# Poly Haven's map names and the suffixes TerrainTextureSets reads.
$maps = [ordered]@{ 'Diffuse' = 'diff'; 'nor_gl' = 'nor_gl'; 'arm' = 'arm'; 'Displacement' = 'disp' }

foreach ($name in $Id) {

    $files = Invoke-RestMethod -Uri "https://api.polyhaven.com/files/$name" -Headers $headers
    $folder = Join-Path $Output $name

    New-Item -ItemType Directory -Force $folder | Out-Null

    foreach ($map in $maps.Keys) {

        $file = $files.$map.$Resolution.jpg

        if ($null -eq $file) {

            throw "$name has no $Resolution $map JPG"

        }

        $target = Join-Path $folder "$($name)_$($maps[$map])_$Resolution.jpg"

        if (-not (Test-Path $target)) {

            Invoke-WebRequest -Uri $file.url -Headers $headers -OutFile $target

        }

    }

    Write-Host "$name ready"

}
