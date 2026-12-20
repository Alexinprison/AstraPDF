$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\AstraPDF\AstraPDF.csproj'
& dotnet build $project -c Release --nologo
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }

$built = Join-Path $root 'src\AstraPDF\bin\Release\net48'
$artifacts = Join-Path $root 'artifacts'
[void][IO.Directory]::CreateDirectory($artifacts)
$stage = Join-Path ([IO.Path]::GetTempPath()) ('AstraPDF-release-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($stage)
$tmpZip = Join-Path $artifacts ('AstraPDF-' + [guid]::NewGuid().ToString('N') + '.zip')
try {
    foreach ($name in 'AstraPDF.exe', 'AstraPDF.exe.config', 'pdfium.dll', 'qpdf30.dll',
                       'libgcc_s_seh-1.dll', 'libstdc++-6.dll', 'libwinpthread-1.dll', 'licenses') {
        Copy-Item -LiteralPath (Join-Path $built $name) -Destination $stage -Recurse
    }
    foreach ($document in 'LICENSE', 'User Guide.md', '使用说明.md') {
        Copy-Item -LiteralPath (Join-Path $root $document) -Destination $stage
    }
    [void][IO.Directory]::CreateDirectory((Join-Path $stage 'docs'))
    foreach ($image in 'reading-controls.png', 'reading-controls-en.png', 'bookmarks-en.png', 'bookmarks-zh.png') {
        Copy-Item -LiteralPath (Join-Path $root "docs\$image") -Destination (Join-Path $stage 'docs')
    }
    Copy-Item -LiteralPath (Join-Path $root 'vendor\pdfium\ORIGIN.md') -Destination (Join-Path $stage 'licenses\ORIGIN.md')
    Copy-Item -LiteralPath (Join-Path $root 'vendor\qpdf\ORIGIN.md') -Destination (Join-Path $stage 'licenses\qpdf\ORIGIN.md')
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::Open($tmpZip, 'Create', [Text.Encoding]::UTF8)
    try {
        foreach ($file in Get-ChildItem -File -Recurse -LiteralPath $stage) {
            $entry = $file.FullName.Substring($stage.Length + 1).Replace('\', '/')
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file.FullName, $entry, 'Optimal')
        }
    }
    finally { $zip.Dispose() }
    $version = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $stage 'AstraPDF.exe')).Version
    $packageVersion = if ($version.Build -eq 0) { $version.ToString(2) } else { $version.ToString(3) }
    $release = Join-Path $artifacts "AstraPDF-$packageVersion-win-x64.zip"
    if (-not ('AstraPDFBuild.AtomicFile' -as [type])) {
        Add-Type -Namespace AstraPDFBuild -Name AtomicFile -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet=System.Runtime.InteropServices.CharSet.Unicode, SetLastError=true)]
public static extern bool MoveFileExW(string source, string destination, uint flags);
'@
    }
    if (![AstraPDFBuild.AtomicFile]::MoveFileExW($tmpZip, $release, 9)) {
        throw [ComponentModel.Win32Exception]::new([Runtime.InteropServices.Marshal]::GetLastWin32Error())
    }
    Write-Output $release
}
finally {
    if (Test-Path -LiteralPath $tmpZip) { Remove-Item -LiteralPath $tmpZip }
    Remove-Item -LiteralPath $stage -Recurse -Force
}
