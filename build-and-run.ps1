# 处理本地构建参数，按选项决定构建后是否启动应用。
# Process local build arguments and launch the application unless the caller requests a build only.
param(
    [switch]$NoLaunch,
    [switch]$CleanProfile,
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$BuildArguments
)

$ErrorActionPreference = 'Stop'
$credentialFile = $null

try
{
    $curseForgeKey = $null
    foreach ($argument in $BuildArguments)
    {
        if ($argument.StartsWith('-curseforgekey=', [StringComparison]::OrdinalIgnoreCase) -and $null -eq $curseForgeKey)
        {
            $curseForgeKey = $argument.Substring('-curseforgekey='.Length)
            if ([string]::IsNullOrWhiteSpace($curseForgeKey) -or $curseForgeKey.Contains("`r") -or $curseForgeKey.Contains("`n"))
            {
                throw 'The CurseForge key must be a nonempty single line.'
            }
        }
        else
        {
            throw 'Supported arguments: -NoLaunch, -CleanProfile and -curseforgekey=KEY. Supply the key only once.'
        }
    }
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue))
    {
        throw 'Install the .NET 8 SDK and Windows SDK / WinUI build tools first.'
    }

    # A fresh directory avoids stale resources and files locked by an earlier test run.
    $runName = Get-Date -Format 'yyyyMMdd-HHmmss-fff'
    $outputDirectory = Join-Path $PSScriptRoot ".artifacts/local-runs/$runName-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
    $project = Join-Path $PSScriptRoot 'CMCLauncher.WinUI/CMCLauncher.WinUI.csproj'
    $publishArguments = @('publish', $project, '-c', 'Release', '-p:Platform=x64', '-r', 'win-x64', '--self-contained', 'true', '-o', $outputDirectory, '--nologo')
    if ($null -ne $curseForgeKey)
    {
        # Only the temporary path reaches MSBuild; the credential is never printed.
        $credentialFile = Join-Path ([IO.Path]::GetTempPath()) ("CMCLauncher-curseforge-$([guid]::NewGuid().ToString('N')).json")
        $configuration = @{ apiKey = $curseForgeKey } | ConvertTo-Json -Compress
        [IO.File]::WriteAllText($credentialFile, $configuration, [Text.UTF8Encoding]::new($false))
        $publishArguments += "-p:CurseForgeConfigurationFile=$credentialFile"
    }

    Push-Location $PSScriptRoot
    try
    {
        Write-Host 'Building CMCLauncher for local testing...'
        & dotnet @publishArguments
        if ($LASTEXITCODE -ne 0)
        {
            throw "Build failed (exit code $LASTEXITCODE)."
        }
    }
    finally
    {
        Pop-Location
    }

    $executable = Join-Path $outputDirectory 'CMCLauncher.exe'
    if (-not (Test-Path -LiteralPath $executable -PathType Leaf))
    {
        throw "Build output is missing: $executable"
    }

    Write-Host "Build output: $outputDirectory"
    if (-not $NoLaunch)
    {
        # Prefer the user's normal profile. A clean profile is useful for first-run testing.
        $launcherArgument = if ($CleanProfile) { '--local-test' } else { '--local-run' }
        $process = Start-Process -FilePath $executable -WorkingDirectory $outputDirectory -ArgumentList $launcherArgument -PassThru
        $startupDeadline = [Diagnostics.Stopwatch]::StartNew()
        do
        {
            $process.Refresh()
            if ($process.HasExited)
            {
                if ($process.ExitCode -eq 3 -and -not $CleanProfile)
                {
                    throw 'The saved profile is in use by a regular launcher, an older test build, or a test build with active work. Close it first, or use -CleanProfile.'
                }
                throw "The test build exited before opening a window (exit code $($process.ExitCode))."
            }
            if ($process.MainWindowHandle -ne [IntPtr]::Zero)
            {
                break
            }
            Start-Sleep -Milliseconds 150
        } while ($startupDeadline.Elapsed.TotalSeconds -lt 20)

        if ($process.MainWindowHandle -eq [IntPtr]::Zero)
        {
            throw "The test build did not open a window within 20 seconds (PID $($process.Id))."
        }
        Write-Host "CMCLauncher test window opened (PID $($process.Id))."
        if ($CleanProfile)
        {
            Write-Host "Test profile: $(Join-Path $outputDirectory 'test-data')"
        }
        else
        {
            Write-Host "Profile: $(Join-Path ([Environment]::GetFolderPath('ApplicationData')) 'CMCLauncher.Native')"
        }
    }
    exit 0
}
catch
{
    Write-Host $_.Exception.Message -ForegroundColor Red
    exit 1
}
finally
{
    if ($credentialFile -and (Test-Path -LiteralPath $credentialFile))
    {
        Remove-Item -LiteralPath $credentialFile -Force
    }
    $curseForgeKey = $null
    $configuration = $null
}
