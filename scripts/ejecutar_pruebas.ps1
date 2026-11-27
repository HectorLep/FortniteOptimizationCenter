<#
.SYNOPSIS
  Compila la solucion y ejecuta las pruebas automatizadas sin telemetria
  (CLI de .NET y plataforma de pruebas de Microsoft desactivadas).
#>
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:TESTINGPLATFORM_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$root = Split-Path $PSScriptRoot -Parent
dotnet test (Join-Path $root 'tests\FOC.Tests\FOC.Tests.csproj') -c Release --nologo
exit $LASTEXITCODE
