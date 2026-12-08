# Builds the Ntfy Messages widget (ARM64) and registers it with Windows as a development
# package, so it appears in the Widgets board's "Add widgets" list and in the Start menu.
# Needs: .NET SDK 10, Developer Mode on, Windows App Runtime 1.8. Re-run after any change.
# Run it from a normal PowerShell window (not from inside another packaged app).
$ErrorActionPreference = 'Stop'
$src = $PSScriptRoot
# Outside OneDrive (on-demand sync could remove files Windows runs) and outside AppData
# (writes there from a packaged app are redirected to that app's private storage).
$dest = Join-Path $env:USERPROFILE 'Apps\NtfyWidget'

# Stop a running copy so its files can be replaced. The package is updated in place
# (not uninstalled), so the pinned widget and your settings stay.
Get-Process NtfyWidget -ErrorAction SilentlyContinue | Stop-Process -Force

dotnet publish "$src\NtfyWidget.csproj" -c Release -r win-arm64 --self-contained true -o $dest
if ($LASTEXITCODE -ne 0) { throw 'build failed' }

$rt = Get-AppxPackage -Name 'Microsoft.WindowsAppRuntime.1.8' |
    Where-Object { $_.Architecture -eq 'Arm64' -and $_.IsFramework } |
    Sort-Object { [version]$_.Version } | Select-Object -Last 1
if (-not $rt) { throw 'Windows App Runtime 1.8 (ARM64) is not installed' }

$manifest = (Get-Content "$src\Package\AppxManifest.xml" -Raw).Replace('__RUNTIME_MIN_VERSION__', $rt.Version)
$target = "$dest\AppxManifest.xml"
$current = if (Test-Path $target) { (Get-Content $target -Raw).Trim() } else { '' }
if ($current -ne $manifest.Trim()) {
    # Windows locks the manifest of a registered package; a changed manifest needs a
    # reinstall (settings kept), after which the widget has to be pinned again.
    $old = Get-AppxPackage -Name 'NtfyMessages.Widget'
    if ($old) {
        Write-Host 'Package manifest changed: reinstalling. Pin the widget again afterwards.'
        $old | Remove-AppxPackage -PreserveApplicationData
    }
    Set-Content -Path $target -Value $manifest -Encoding UTF8
}
New-Item -ItemType Directory -Force "$dest\Images", "$dest\Public" | Out-Null

# Draw the icons and the preview picture (once; they are locked while registered):
# a teal rounded badge with an envelope.
Add-Type -AssemblyName System.Drawing
function New-Badge([int]$w, [int]$h, [string]$text, [string]$file) {
    if (Test-Path $file) { return }
    $bmp = New-Object System.Drawing.Bitmap $w, $h
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'
    $g.Clear([System.Drawing.Color]::Transparent)
    $brush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(51, 133, 116))
    $r = [int]($w / 5)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc(0, 0, $r * 2, $r * 2, 180, 90); $path.AddArc($w - 1 - $r * 2, 0, $r * 2, $r * 2, 270, 90)
    $path.AddArc($w - 1 - $r * 2, $h - 1 - $r * 2, $r * 2, $r * 2, 0, 90); $path.AddArc(0, $h - 1 - $r * 2, $r * 2, $r * 2, 90, 90)
    $path.CloseFigure(); $g.FillPath($brush, $path)
    $font = New-Object System.Drawing.Font 'Segoe UI Symbol', ([float]($h * 0.5)), ([System.Drawing.FontStyle]::Bold), ([System.Drawing.GraphicsUnit]::Pixel)
    $sf = New-Object System.Drawing.StringFormat; $sf.Alignment = 'Center'; $sf.LineAlignment = 'Center'
    $g.DrawString($text, $font, [System.Drawing.Brushes]::White, (New-Object System.Drawing.RectangleF 0, 0, $w, $h), $sf)
    $bmp.Save($file, [System.Drawing.Imaging.ImageFormat]::Png); $g.Dispose(); $bmp.Dispose()
}
$glyph = [string][char]0x2709
New-Badge 44 44 $glyph "$dest\Images\Square44x44Logo.png"
New-Badge 150 150 $glyph "$dest\Images\Square150x150Logo.png"
New-Badge 50 50 $glyph "$dest\Images\StoreLogo.png"
New-Badge 300 304 $glyph "$dest\Images\Screenshot.png"

Add-AppxPackage -Register "$dest\AppxManifest.xml" -ForceApplicationShutdown
Get-AppxPackage -Name 'NtfyMessages.Widget' | Select-Object Name, Version, Architecture, Status
