<#
.SYNOPSIS
  Compila la version Release de Fortnite Optimization Center en la carpeta 'publicado'.
  Dependiente del runtime de .NET 10 de escritorio (ya instalado con el SDK). No instala nada,
  no crea accesos directos y no toca el registro: solo genera archivos en la carpeta del proyecto.
#>
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $root 'publicado'
dotnet publish (Join-Path $root 'src\FOC.App\FOC.App.csproj') -c Release -o $out --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
"Aplicacion lista: " + (Join-Path $out 'FortniteOptimizationCenter.exe')
