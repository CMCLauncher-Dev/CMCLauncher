# 在仅有主程序的临时目录中验证单文件版本能否准备自己的运行环境。
# Check that the executable can prepare its runtime in an otherwise empty directory.
param([Parameter(Mandatory = $true)][string]$ExecutablePath)
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $ExecutablePath).Path
$checkRoot = Join-Path ([IO.Path]::GetTempPath()) ('CMCLauncher-singlefile-check-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $checkRoot | Out-Null
$executable = Join-Path $checkRoot ([IO.Path]::GetFileName($source))
Copy-Item -LiteralPath $source -Destination $executable
if (@(Get-ChildItem -LiteralPath $checkRoot -Force).Count -ne 1) { throw 'The single-file smoke test must start with only its executable.' }
$report = Join-Path $checkRoot 'runtime.txt'
$process = Start-Process -FilePath $executable -ArgumentList @('--verify-singlefile-runtime', ('"' + $report + '"')) -WindowStyle Hidden -PassThru
try
{
    if (!$process.WaitForExit(60000))
    {
        $process.Kill($true)
        throw 'Single-file activation timed out.'
    }
    if ($process.ExitCode -ne 0 -or !(Test-Path -LiteralPath $report)) { throw "Single-file activation failed. Check $checkRoot" }
    if ((Get-Content -LiteralPath $report) -notcontains 'activation=success') { throw 'WinUI activation was not verified.' }
    if (Test-Path -Path (Join-Path $checkRoot 'plugins/CMC.Tool.*.dll')) { throw 'Unexpected bundled tool plugins.' }
    $cmcl = Join-Path $checkRoot 'cmcl'
    # 自带文件同步到 Default/，外层 locales/、themes/ 留给用户文件。
    $bundledLanguage = Join-Path $cmcl 'locales/Default/en_us.json'
    if (!(Test-Path -LiteralPath $bundledLanguage) -or !(Test-Path -LiteralPath (Join-Path $cmcl 'themes/Default/craft.json'))) { throw 'Bundled launcher files were not synced into the cmcl Default folders.' }
    Write-Output 'Single-file cold-start WinUI activation passed.'
    $bundledHash = (Get-FileHash -LiteralPath $bundledLanguage).Hash
    [IO.File]::AppendAllText($bundledLanguage, "`n")
    $language = Join-Path $cmcl 'locales/en_us.json'
    [IO.File]::WriteAllText($language, '{"code":"en_us","displayName":"English","strings":{"Save":"Save (user edit)"}}')
    $languageHash = (Get-FileHash -LiteralPath $language).Hash
    $configuration = Join-Path $cmcl 'frpc/configs/preserve.toml'
    New-Item -ItemType Directory -Path (Split-Path -Parent $configuration) -Force | Out-Null
    [IO.File]::WriteAllText($configuration, 'serverAddr = "127.0.0.1"')
    $warm = Start-Process -FilePath $executable -ArgumentList @('--verify-singlefile-runtime', ('"' + $report + '"')) -WindowStyle Hidden -PassThru
    try
    {
        if (!$warm.WaitForExit(60000)) { $warm.Kill($true); throw 'Single-file warm startup timed out.' }
        if ($warm.ExitCode -ne 0 -or (Get-FileHash -LiteralPath $language).Hash -ne $languageHash -or [IO.File]::ReadAllText($configuration) -ne 'serverAddr = "127.0.0.1"') { throw 'Single-file warm startup did not preserve editable files.' }
        if ((Get-FileHash -LiteralPath $bundledLanguage).Hash -ne $bundledHash) { throw 'Single-file warm startup did not restore the bundled Default language pack.' }
    }
    finally { $warm.Dispose() }
    Write-Output 'Single-file warm startup restores Default packs and preserves user language edits and frpc configurations.'
}
finally { $process.Dispose() }
