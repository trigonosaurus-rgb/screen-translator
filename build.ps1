# Собирает ScreenTranslator.exe компилятором, который уже есть в Windows. Ничего устанавливать не нужно.
param([string]$OutDir = $PSScriptRoot)
$ErrorActionPreference = 'Stop'
$net = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$winmd = "$env:WINDIR\System32\WinMetadata"
$src = Join-Path $PSScriptRoot 'src'

$refs = @(
    'System.dll', 'System.Core.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll', 'System.Net.Http.dll',
    'System.Security.dll', 'System.Web.Extensions.dll', 'System.Runtime.dll', 'System.Threading.Tasks.dll',
    'System.Runtime.InteropServices.WindowsRuntime.dll', 'System.Runtime.WindowsRuntime.dll'
) | ForEach-Object { "/r:$net\$_" }
$refs += 'Foundation', 'Globalization', 'Graphics', 'Media', 'Storage' | ForEach-Object { "/r:$winmd\Windows.$_.winmd" }

# Запущенный exe нельзя перезаписать, но можно переименовать: новая версия заработает после перезапуска программы.
$exe = Join-Path $OutDir 'ScreenTranslator.exe'
$old = Join-Path $OutDir 'ScreenTranslator.old.exe'
if (Test-Path $old) { Remove-Item $old -ErrorAction SilentlyContinue }
if ((Test-Path $exe) -and -not (Test-Path $old)) { Rename-Item $exe $old }

& "$net\csc.exe" /nologo /codepage:65001 /utf8output /target:winexe /platform:x64 /optimize+ /warn:4 `
    "/out:$OutDir\ScreenTranslator.exe" "/win32manifest:$src\app.manifest" "/win32icon:$src\app.ico" "/resource:$src\app.ico,app.ico" `
    $refs "$src\*.cs"
if ($LASTEXITCODE -ne 0) { throw "Сборка не удалась (код $LASTEXITCODE)." }
Remove-Item $old -ErrorAction SilentlyContinue
Write-Host "Готово: $exe"
exit 0
